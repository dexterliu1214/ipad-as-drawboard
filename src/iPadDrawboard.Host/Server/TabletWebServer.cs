using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using iPadDrawboard.Host.Models;
using iPadDrawboard.Host.Native;
using iPadDrawboard.Host.Update;

namespace iPadDrawboard.Host.Server;

public sealed class TabletWebServer : IAsyncDisposable
{
    private readonly TabletConfig _config;
    private readonly SyntheticPenInjector _penInjector;
    private readonly Win32Keyboard _keyboard;
    private readonly ScreenStreamService _streamService;
    private readonly int _port;

    private readonly object _sessionLock = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    private WebApplication? _app;
    private WebSocket? _activeSocket;
    private string? _clientAddress;
    private CancellationTokenSource? _sessionCts;
    private string _boundAddresses = string.Empty;

    public int Port => _port;

    public string BoundAddresses => _boundAddresses;

    public bool IsClientConnected
    {
        get
        {
            lock (_sessionLock)
            {
                return _activeSocket is { State: WebSocketState.Open };
            }
        }
    }

    public string? ClientAddress
    {
        get
        {
            lock (_sessionLock) return _clientAddress;
        }
    }

    public TabletWebServer(
        TabletConfig config,
        SyntheticPenInjector penInjector,
        Win32Keyboard keyboard,
        ScreenStreamService streamService,
        int port = 8765)
    {
        _config = config;
        _penInjector = penInjector;
        _keyboard = keyboard;
        _streamService = streamService;
        _port = port;

        _config.Changed += OnConfigChanged;
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        var webRoot = ResolveWebRoot();

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory,
            WebRootPath = webRoot
        });

        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            // Explicitly listen on all IPv4 and IPv6 interfaces (dual-stack)
            // and take precedence over any ASPNETCORE_URLS environment variable.
            options.ListenAnyIP(_port);
        });

        var app = builder.Build();

        app.UseWebSockets(new WebSocketOptions
        {
            KeepAliveInterval = TimeSpan.FromSeconds(15)
        });

        bool hasDiskWebRoot = File.Exists(Path.Combine(webRoot, "index.html"));
        if (hasDiskWebRoot)
        {
            var fileProvider = new PhysicalFileProvider(webRoot);
            app.UseDefaultFiles(new DefaultFilesOptions
            {
                FileProvider = fileProvider
            });
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = fileProvider,
                OnPrepareResponse = ctx =>
                {
                    // Prevent stale Safari caching while developing/updating
                    ctx.Context.Response.Headers.CacheControl = "no-cache";
                }
            });
        }
        else
        {
            MapEmbeddedStaticAssets(app);
        }

        app.MapGet("/api/health", () => Results.Ok(new
        {
            status = "ok",
            version = AutoUpdater.GetCurrentVersionString(),
            deviceReady = _penInjector.IsDeviceReady,
            streamEnabled = _config.StreamEnabled,
            webRoot = hasDiskWebRoot ? webRoot : "(embedded)",
            resources = typeof(TabletWebServer).Assembly.GetManifestResourceNames()
        }));

        app.Map("/ws", HandleWebSocketEndpointAsync);
        app.Map("/ws/video", _streamService.HandleVideoWebSocketAsync);

        _app = app;
        await app.StartAsync(ct);

        var server = app.Services.GetRequiredService<IServer>();
        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses;
        _boundAddresses = addresses is { Count: > 0 }
            ? string.Join(", ", addresses)
            : $"(未回報監聽位址，預期 Port {_port})";
    }

    private static string ResolveWebRoot()
    {
        string besideExe = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (Directory.Exists(besideExe))
            return besideExe;

        string currentDir = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
        if (Directory.Exists(currentDir))
            return currentDir;

        return besideExe;
    }

    private static void MapEmbeddedStaticAssets(WebApplication app)
    {
        var assembly = typeof(TabletWebServer).Assembly;
        string[] allNames = assembly.GetManifestResourceNames();

        string? FindResource(string fileName)
        {
            return allNames.FirstOrDefault(n =>
                n.Equals($"wwwroot/{fileName}", StringComparison.OrdinalIgnoreCase) ||
                n.EndsWith($"/{fileName}", StringComparison.OrdinalIgnoreCase) ||
                n.EndsWith($".{fileName}", StringComparison.OrdinalIgnoreCase) ||
                n.Equals(fileName, StringComparison.OrdinalIgnoreCase));
        }

        var assetMap = new Dictionary<string, (string FileName, string ContentType)>(StringComparer.OrdinalIgnoreCase)
        {
            ["/"] = ("index.html", "text/html; charset=utf-8"),
            ["/index.html"] = ("index.html", "text/html; charset=utf-8"),
            ["/styles.css"] = ("styles.css", "text/css; charset=utf-8"),
            ["/app.js"] = ("app.js", "application/javascript; charset=utf-8"),
            ["/manifest.json"] = ("manifest.json", "application/manifest+json; charset=utf-8"),
            ["/icon.svg"] = ("icon.svg", "image/svg+xml")
        };

        foreach (var (route, info) in assetMap)
        {
            string? resolvedName = FindResource(info.FileName);
            string contentType = info.ContentType;

            app.MapGet(route, async context =>
            {
                if (resolvedName is null)
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    await context.Response.WriteAsync($"Embedded asset not found: {info.FileName}");
                    return;
                }

                using Stream? stream = assembly.GetManifestResourceStream(resolvedName);
                if (stream is null)
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }

                context.Response.ContentType = contentType;
                context.Response.Headers.CacheControl = "no-cache";
                await stream.CopyToAsync(context.Response.Body, context.RequestAborted);
            });
        }
    }

    private async Task HandleWebSocketEndpointAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsync("WebSocket endpoint");
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        string remoteIp = context.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "unknown";

        CancellationTokenSource myCts = new();
        WebSocket? previousSocket;
        CancellationTokenSource? previousCts;

        lock (_sessionLock)
        {
            previousSocket = _activeSocket;
            previousCts = _sessionCts;
            _activeSocket = socket;
            _sessionCts = myCts;
            _clientAddress = remoteIp;
        }

        // Kick previous stale session if iPad reconnected / refreshed
        if (previousCts is not null)
        {
            try { previousCts.Cancel(); } catch { }
            previousCts.Dispose();
        }
        if (previousSocket is { State: WebSocketState.Open })
        {
            try
            {
                await previousSocket.CloseAsync(
                    WebSocketCloseStatus.NormalClosure,
                    "Replaced by newer connection",
                    CancellationToken.None);
            }
            catch { }
        }

        _penInjector.ResetState();
        _keyboard.ReleaseAllHeldKeys();

        try
        {
            await SendConfigAsync(socket, myCts.Token);
            await ReceiveLoopAsync(socket, myCts.Token);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown or replaced session
        }
        catch (WebSocketException)
        {
            // Client dropped connection abruptly
        }
        finally
        {
            bool wasActive = false;
            lock (_sessionLock)
            {
                if (ReferenceEquals(_activeSocket, socket))
                {
                    _activeSocket = null;
                    _clientAddress = null;
                    _sessionCts = null;
                    wasActive = true;
                }
            }

            if (wasActive)
            {
                _penInjector.ResetState();
                _keyboard.ReleaseAllHeldKeys();
            }

            myCts.Dispose();
        }
    }

    private async Task ReceiveLoopAsync(WebSocket socket, CancellationToken ct)
    {
        byte[] buffer = new byte[4096];

        while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(), ct);

            if (result.MessageType == WebSocketMessageType.Close)
            {
                if (socket.State == WebSocketState.CloseReceived)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Closed", CancellationToken.None);
                }
                break;
            }

            if (!result.EndOfMessage)
            {
                // Accumulate rare fragmented message
                using var ms = new MemoryStream();
                ms.Write(buffer, 0, result.Count);
                while (!result.EndOfMessage)
                {
                    result = await socket.ReceiveAsync(buffer.AsMemory(), ct);
                    ms.Write(buffer, 0, result.Count);
                }
                ProcessMessage(socket, result.MessageType, ms.GetBuffer().AsMemory(0, (int)ms.Length), ct);
            }
            else
            {
                ProcessMessage(socket, result.MessageType, buffer.AsMemory(0, result.Count), ct);
            }
        }
    }

    private void ProcessMessage(
        WebSocket socket,
        WebSocketMessageType messageType,
        ReadOnlyMemory<byte> data,
        CancellationToken ct)
    {
        if (messageType == WebSocketMessageType.Binary)
        {
            HandleBinaryFrame(socket, data, ct);
        }
        else if (messageType == WebSocketMessageType.Text)
        {
            HandleTextFrame(data.Span);
        }
    }

    private void HandleBinaryFrame(WebSocket socket, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        var span = data.Span;
        if (span.Length == 0) return;

        byte packetType = span[0];

        if (packetType == PenPacket.PacketTypeSingle && span.Length >= PenPacket.SinglePacketSize)
        {
            if (PenPacket.TryParsePayload(span.Slice(1, PenPacket.PayloadSize), out var packet))
            {
                _penInjector.HandlePacket(in packet);
            }
            return;
        }

        if (packetType == PenPacket.PacketTypeBatch && span.Length >= 2)
        {
            int count = span[1];
            int offset = 2;
            for (int i = 0; i < count && offset + PenPacket.PayloadSize <= span.Length; i++)
            {
                if (PenPacket.TryParsePayload(span.Slice(offset, PenPacket.PayloadSize), out var packet))
                {
                    _penInjector.HandlePacket(in packet);
                }
                offset += PenPacket.PayloadSize;
            }
            return;
        }

        if (packetType == PenPacket.PacketTypePing && span.Length >= 9)
        {
            byte[] pong = new byte[9];
            pong[0] = PenPacket.PacketTypePong;
            span.Slice(1, 8).CopyTo(pong.AsSpan(1, 8));
            _ = SendBytesAsync(socket, pong, WebSocketMessageType.Binary, ct);
        }
    }

    private void HandleTextFrame(ReadOnlySpan<byte> utf8)
    {
        try
        {
            using var doc = JsonDocument.Parse(utf8.ToArray());
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeEl))
                return;

            string? type = typeEl.GetString();
            if (string.Equals(type, "key", StringComparison.OrdinalIgnoreCase))
            {
                string action = root.TryGetProperty("action", out var actionEl)
                    ? actionEl.GetString() ?? "tap"
                    : "tap";

                if (action == "releaseAll")
                {
                    _keyboard.ReleaseAllHeldKeys();
                    return;
                }

                if (!root.TryGetProperty("keys", out var keysEl) || keysEl.ValueKind != JsonValueKind.Array)
                    return;

                var keys = new List<string>();
                foreach (var item in keysEl.EnumerateArray())
                {
                    string? k = item.GetString();
                    if (!string.IsNullOrEmpty(k))
                        keys.Add(k);
                }

                switch (action)
                {
                    case "tap":
                        _keyboard.TapChord(keys);
                        break;
                    case "down":
                        _keyboard.KeyDown(keys);
                        break;
                    case "up":
                        _keyboard.KeyUp(keys);
                        break;
                }
            }
        }
        catch
        {
            // Ignore malformed control JSON
        }
    }

    private void OnConfigChanged()
    {
        WebSocket? socket;
        lock (_sessionLock)
        {
            socket = _activeSocket;
        }

        if (socket is { State: WebSocketState.Open })
        {
            _ = SendConfigAsync(socket, CancellationToken.None);
        }
    }

    private Task SendConfigAsync(WebSocket socket, CancellationToken ct)
    {
        string json = JsonSerializer.Serialize(_config.ToClientConfigMessage());
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        return SendBytesAsync(socket, bytes, WebSocketMessageType.Text, ct);
    }

    private async Task SendBytesAsync(
        WebSocket socket,
        byte[] payload,
        WebSocketMessageType messageType,
        CancellationToken ct)
    {
        if (socket.State != WebSocketState.Open) return;

        try
        {
            await _sendLock.WaitAsync(ct);
        }
        catch
        {
            return;
        }
        try
        {
            if (socket.State == WebSocketState.Open)
            {
                await socket.SendAsync(payload.AsMemory(), messageType, endOfMessage: true, ct);
            }
        }
        catch
        {
            // Ignore send errors on closing sockets
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _config.Changed -= OnConfigChanged;
        _streamService.StopActiveSession();

        WebSocket? socket;
        CancellationTokenSource? sessionCts;
        lock (_sessionLock)
        {
            socket = _activeSocket;
            sessionCts = _sessionCts;
            _activeSocket = null;
            _sessionCts = null;
        }

        if (sessionCts is not null)
        {
            try { sessionCts.Cancel(); } catch { }
            sessionCts.Dispose();
        }

        if (socket is { State: WebSocketState.Open })
        {
            try
            {
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Server stopping", CancellationToken.None);
            }
            catch { }
        }

        if (_app is not null)
        {
            try
            {
                await _app.StopAsync();
                await _app.DisposeAsync();
            }
            catch { }
            _app = null;
        }

        _sendLock.Dispose();
    }
}
