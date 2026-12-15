using System.Drawing;

namespace iPadDrawboard.Host.Models;

public sealed record MonitorOption(string Id, string DisplayName, Rectangle Bounds)
{
    public override string ToString() => DisplayName;
}

public sealed record ResolutionOption(int MaxWidth, string Label)
{
    public override string ToString() => Label;
}

public sealed class TabletConfig
{
    private readonly object _lock = new();

    private Rectangle _targetBounds = new(0, 0, 1920, 1080);
    private string _monitorName = "Primary Display";
    private bool _lockAspectRatio = true;
    private double _pressureGamma = 1.0; // <1 softer, 1 linear, >1 firmer
    private bool _invertTiltX = false;
    private bool _invertTiltY = false;

    // Screen Mirroring (Phase 3) settings
    private bool _streamEnabled = true;
    private int _streamMaxWidth = 1600; // 0 = native
    private int _streamFps = 60;
    private int _streamQuality = 78;    // JPEG quality 45..95
    private bool _streamShowCursor = true;

    public event Action? Changed;

    public Rectangle TargetBounds
    {
        get { lock (_lock) return _targetBounds; }
    }

    public string MonitorName
    {
        get { lock (_lock) return _monitorName; }
    }

    public bool LockAspectRatio
    {
        get { lock (_lock) return _lockAspectRatio; }
        set
        {
            bool changed;
            lock (_lock)
            {
                changed = _lockAspectRatio != value;
                _lockAspectRatio = value;
            }
            if (changed) Changed?.Invoke();
        }
    }

    public double PressureGamma
    {
        get { lock (_lock) return _pressureGamma; }
        set
        {
            double clamped = Math.Clamp(value, 0.3, 3.0);
            bool changed;
            lock (_lock)
            {
                changed = Math.Abs(_pressureGamma - clamped) > 0.001;
                _pressureGamma = clamped;
            }
            if (changed) Changed?.Invoke();
        }
    }

    public bool InvertTiltX
    {
        get { lock (_lock) return _invertTiltX; }
        set { lock (_lock) _invertTiltX = value; }
    }

    public bool InvertTiltY
    {
        get { lock (_lock) return _invertTiltY; }
        set { lock (_lock) _invertTiltY = value; }
    }

    public bool StreamEnabled
    {
        get { lock (_lock) return _streamEnabled; }
        set
        {
            bool changed;
            lock (_lock)
            {
                changed = _streamEnabled != value;
                _streamEnabled = value;
            }
            if (changed) Changed?.Invoke();
        }
    }

    public int StreamMaxWidth
    {
        get { lock (_lock) return _streamMaxWidth; }
        set
        {
            int sanitized = value <= 0 ? 0 : Math.Clamp(value, 640, 3840);
            bool changed;
            lock (_lock)
            {
                changed = _streamMaxWidth != sanitized;
                _streamMaxWidth = sanitized;
            }
            if (changed) Changed?.Invoke();
        }
    }

    public int StreamFps
    {
        get { lock (_lock) return _streamFps; }
        set
        {
            int clamped = Math.Clamp(value, 10, 60);
            bool changed;
            lock (_lock)
            {
                changed = _streamFps != clamped;
                _streamFps = clamped;
            }
            if (changed) Changed?.Invoke();
        }
    }

    public int StreamQuality
    {
        get { lock (_lock) return _streamQuality; }
        set
        {
            int clamped = Math.Clamp(value, 45, 95);
            bool changed;
            lock (_lock)
            {
                changed = _streamQuality != clamped;
                _streamQuality = clamped;
            }
            if (changed) Changed?.Invoke();
        }
    }

    public bool StreamShowCursor
    {
        get { lock (_lock) return _streamShowCursor; }
        set
        {
            bool changed;
            lock (_lock)
            {
                changed = _streamShowCursor != value;
                _streamShowCursor = value;
            }
            if (changed) Changed?.Invoke();
        }
    }

    public void SetTargetMonitor(MonitorOption monitor)
    {
        lock (_lock)
        {
            _targetBounds = monitor.Bounds;
            _monitorName = monitor.DisplayName;
        }
        Changed?.Invoke();
    }

    public object ToClientConfigMessage()
    {
        lock (_lock)
        {
            return new
            {
                type = "config",
                monitorWidth = Math.Max(1, _targetBounds.Width),
                monitorHeight = Math.Max(1, _targetBounds.Height),
                monitorName = _monitorName,
                lockAspect = _lockAspectRatio,
                pressureGamma = _pressureGamma,
                streamEnabled = _streamEnabled
            };
        }
    }
}

public sealed class TelemetrySnapshot
{
    public bool IsConnected { get; set; }
    public string? ClientAddress { get; set; }
    public string PenStateText { get; set; } = "待機中";
    public int ScreenX { get; set; }
    public int ScreenY { get; set; }
    public uint Pressure { get; set; }
    public int TiltX { get; set; }
    public int TiltY { get; set; }
    public bool IsEraser { get; set; }
    public double PacketsPerSecond { get; set; }
    public string? LastError { get; set; }
}

public sealed class StreamTelemetrySnapshot
{
    public bool IsStreaming { get; set; }
    public string Engine { get; set; } = "待機";
    public double Fps { get; set; }
    public double BandwidthMbps { get; set; }
    public int OutputWidth { get; set; }
    public int OutputHeight { get; set; }
    public string StatusText { get; set; } = "未啟動（iPad 開啟鏡像後自動開始）";
}
