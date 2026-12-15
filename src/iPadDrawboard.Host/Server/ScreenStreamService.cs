using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.WebSockets;
using Microsoft.AspNetCore.Http;
using iPadDrawboard.Host.Capture;
using iPadDrawboard.Host.Models;

namespace iPadDrawboard.Host.Server;

public sealed class ScreenStreamService : IDisposable
{
    private const int MaxFramesInFlight = 2;
    private const byte PacketTypeKeyframeRequest = 0x22;

    private readonly TabletConfig _config;
    private readonly object _sessionLock = new();
    private readonly object _statsLock = new();

    private WebSocket? _activeSocket;
    private CancellationTokenSource? _sessionCts;
    private volatile bool _forceKeyframe;

    // Telemetry
    private bool _isStreaming;
    private string _engine = "待機";
    private double _fps;
    private double _bandwidthMbps;
    private int _outputWidth;
    private int _outputHeight;
    private string _statusText = "待機中（iPad 開啟鏡像後自動開始）";

    public ScreenStreamService(TabletConfig config)
    {
        _config = config;
        _config.Changed += OnConfigChanged;
    }

    public StreamTelemetrySnapshot GetTelemetry()
    {
        lock (_statsLock)
        {
            return new StreamTelemetrySnapshot
            {
                IsStreaming = _isStreaming,
                Engine = _engine,
                Fps = _fps,
                BandwidthMbps = _bandwidthMbps,
                OutputWidth = _outputWidth,
                OutputHeight = _outputHeight,
                StatusText = _statusText
            };
        }
    }

    private void OnConfigChanged()
    {
        _forceKeyframe = true;
    }

    public async Task HandleVideoWebSocketAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsync("Video WebSocket endpoint");
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var myCts = new CancellationTokenSource();
        WebSocket? prevSocket;
        CancellationTokenSource? prevCts;

        lock (_sessionLock)
        {
            prevSocket = _activeSocket;
            prevCts = _sessionCts;
            _activeSocket = socket;
            _sessionCts = myCts;
        }

        if (prevCts is not null)
        {
            try { prevCts.Cancel(); } catch { }
            prevCts.Dispose();
        }
        if (prevSocket is { State: WebSocketState.Open })
        {
            try
            {
                await prevSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Replaced", CancellationToken.None);
            }
            catch { }
        }

        long sentSeq = 0;
        long ackedSeq = 0;
        var ackSignal = new SemaphoreSlim(0, 64);

        UpdateStats(isStreaming: true, engine: "初始化", fps: 0, mbps: 0, w: 0, h: 0, status: "正在初始化螢幕擷取...");

        try
        {
            var receiveTask = ReceiveAckLoopAsync(socket, () =>
            {
                Interlocked.Exchange(ref ackedSeq, Volatile.Read(ref sentSeq));
                if (ackSignal.CurrentCount < 4)
                    ackSignal.Release();
            }, ackSeq =>
            {
                long current = Volatile.Read(ref ackedSeq);
                if (ackSeq > current)
                    Interlocked.Exchange(ref ackedSeq, ackSeq);
                if (ackSignal.CurrentCount < 4)
                    ackSignal.Release();
            }, () =>
            {
                _forceKeyframe = true;
            }, myCts.Token);

            var sendTask = Task.Run(() => CaptureAndSendLoopAsync(
                socket,
                () => Interlocked.Increment(ref sentSeq),
                () => Volatile.Read(ref sentSeq) - Volatile.Read(ref ackedSeq),
                ackSignal,
                myCts.Token), myCts.Token);

            await Task.WhenAny(receiveTask, sendTask);
            myCts.Cancel();
            try { await Task.WhenAll(receiveTask, sendTask); } catch { }
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException)
        {
        }
        finally
        {
            bool wasActive = false;
            lock (_sessionLock)
            {
                if (ReferenceEquals(_activeSocket, socket))
                {
                    _activeSocket = null;
                    _sessionCts = null;
                    wasActive = true;
                }
            }

            if (wasActive)
            {
                UpdateStats(
                    isStreaming: false,
                    engine: "待機",
                    fps: 0,
                    mbps: 0,
                    w: 0,
                    h: 0,
                    status: "待機中（iPad 開啟鏡像後自動開始）");
            }

            ackSignal.Dispose();
            myCts.Dispose();
        }
    }

    private static async Task ReceiveAckLoopAsync(
        WebSocket socket,
        Action onResetAck,
        Action<long> onAck,
        Action onKeyframeRequest,
        CancellationToken ct)
    {
        byte[] buffer = new byte[64];

        while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(), ct);
            if (result.MessageType == WebSocketMessageType.Close)
                break;

            if (result.MessageType == WebSocketMessageType.Binary && result.Count >= 1)
            {
                byte pktType = buffer[0];
                if (pktType == FrameEncoder.PacketTypeVideoAck && result.Count >= 5)
                {
                    uint seq = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(1, 4));
                    onAck(seq);
                }
                else if (pktType == PacketTypeKeyframeRequest)
                {
                    onKeyframeRequest();
                    onResetAck();
                }
            }
        }
    }

    private async Task CaptureAndSendLoopAsync(
        WebSocket socket,
        Func<long> nextSeq,
        Func<long> getInFlight,
        SemaphoreSlim ackSignal,
        CancellationToken ct)
    {
        using var capturer = new ScreenCaptureEngine();
        using var encoder = new FrameEncoder();

        var frameClock = Stopwatch.StartNew();
        var statsClock = Stopwatch.StartNew();
        int framesInWindow = 0;
        long bytesInWindow = 0;

        int lastMaxWidth = -1;
        int lastQuality = -1;
        var lastBounds = System.Drawing.Rectangle.Empty;

        _forceKeyframe = true;

        while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            if (!_config.StreamEnabled)
            {
                UpdateStats(false, "已暫停", 0, 0, 0, 0, "Windows 端已關閉螢幕串流");
                await Task.Delay(120, ct);
                _forceKeyframe = true;
                continue;
            }

            // Backpressure: never let more than MaxFramesInFlight queue up on Wi-Fi / Safari
            if (getInFlight() >= MaxFramesInFlight)
            {
                await ackSignal.WaitAsync(35, ct);
                if (getInFlight() >= MaxFramesInFlight)
                    continue;
            }

            int targetFps = _config.StreamFps;
            double frameBudgetMs = 1000.0 / Math.Max(10, targetFps);
            double elapsedMs = frameClock.Elapsed.TotalMilliseconds;
            if (elapsedMs < frameBudgetMs)
            {
                int sleepMs = (int)Math.Floor(frameBudgetMs - elapsedMs);
                if (sleepMs > 0)
                {
                    await Task.Delay(sleepMs, ct);
                }
            }
            frameClock.Restart();

            var bounds = _config.TargetBounds;
            int maxWidth = _config.StreamMaxWidth;
            int quality = _config.StreamQuality;
            bool showCursor = _config.StreamShowCursor;

            if (bounds != lastBounds)
            {
                capturer.Configure(bounds);
                lastBounds = bounds;
                _forceKeyframe = true;
            }

            if (maxWidth != lastMaxWidth || quality != lastQuality)
            {
                lastMaxWidth = maxWidth;
                lastQuality = quality;
                _forceKeyframe = true;
            }

            bool needKeyframe = _forceKeyframe;
            if (needKeyframe)
            {
                _forceKeyframe = false;
            }

            int acquireTimeout = Math.Clamp((int)(frameBudgetMs * 0.8), 4, 25);
            var captured = capturer.CaptureNext(showCursor, needKeyframe, acquireTimeout);
            if (captured is null)
            {
                // Still update telemetry to 0 FPS when screen is completely static
                if (statsClock.ElapsedMilliseconds >= 1000)
                {
                    double secs = statsClock.Elapsed.TotalSeconds;
                    UpdateStats(
                        true,
                        capturer.EngineName,
                        framesInWindow / secs,
                        (bytesInWindow * 8.0) / (secs * 1_000_000.0),
                        _outputWidth,
                        _outputHeight,
                        $"串流中 ({capturer.EngineName})");
                    framesInWindow = 0;
                    bytesInWindow = 0;
                    statsClock.Restart();
                }
                continue;
            }

            uint seq = (uint)nextSeq();
            var (packet, outW, outH) = encoder.Encode(captured, maxWidth, quality, seq);

            if (socket.State != WebSocketState.Open || ct.IsCancellationRequested)
                break;

            await socket.SendAsync(packet.AsMemory(), WebSocketMessageType.Binary, endOfMessage: true, ct);

            framesInWindow++;
            bytesInWindow += packet.Length;

            if (statsClock.ElapsedMilliseconds >= 1000)
            {
                double secs = statsClock.Elapsed.TotalSeconds;
                UpdateStats(
                    true,
                    captured.EngineName,
                    framesInWindow / secs,
                    (bytesInWindow * 8.0) / (secs * 1_000_000.0),
                    outW,
                    outH,
                    $"串流中 ({captured.EngineName})");
                framesInWindow = 0;
                bytesInWindow = 0;
                statsClock.Restart();
            }
            else if (_outputWidth != outW || _outputHeight != outH)
            {
                UpdateStats(true, captured.EngineName, _fps, _bandwidthMbps, outW, outH, $"串流中 ({captured.EngineName})");
            }
        }
    }

    private void UpdateStats(bool isStreaming, string engine, double fps, double mbps, int w, int h, string status)
    {
        lock (_statsLock)
        {
            _isStreaming = isStreaming;
            _engine = engine;
            _fps = fps;
            _bandwidthMbps = mbps;
            _outputWidth = w;
            _outputHeight = h;
            _statusText = status;
        }
    }

    public void StopActiveSession()
    {
        CancellationTokenSource? cts;
        lock (_sessionLock)
        {
            cts = _sessionCts;
        }

        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
        }
    }

    public void Dispose()
    {
        _config.Changed -= OnConfigChanged;
        StopActiveSession();
    }
}
