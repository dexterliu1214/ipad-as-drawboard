using System.Diagnostics;
using System.Runtime.InteropServices;
using iPadDrawboard.Host.Models;
using static iPadDrawboard.Host.Native.Win32Pointer;

namespace iPadDrawboard.Host.Native;

public sealed class SyntheticPenInjector : IDisposable
{
    private enum InternalPenState
    {
        OutOfRange,
        Hover,
        Down
    }

    private const uint PenPointerId = 1;

    private readonly object _lock = new();
    private readonly TabletConfig _config;
    private readonly POINTER_TYPE_INFO[] _buffer = new POINTER_TYPE_INFO[1];

    private IntPtr _device = IntPtr.Zero;
    private InternalPenState _state = InternalPenState.OutOfRange;
    private bool _disposed;

    // Last known screen state for clean release on disconnect & UI telemetry
    private int _lastX;
    private int _lastY;
    private uint _lastPressure;
    private int _lastTiltX;
    private int _lastTiltY;
    private bool _lastEraser;
    private string? _lastError;

    // Simple 1-second sliding window for packet rate (Hz)
    private readonly Stopwatch _rateClock = Stopwatch.StartNew();
    private int _packetsInWindow;
    private double _packetsPerSecond;

    public SyntheticPenInjector(TabletConfig config)
    {
        _config = config;
        InitializeDevice();
    }

    public bool IsDeviceReady
    {
        get { lock (_lock) return _device != IntPtr.Zero; }
    }

    public string? LastError
    {
        get { lock (_lock) return _lastError; }
    }

    private void InitializeDevice()
    {
        _device = CreateSyntheticPointerDevice(
            POINTER_INPUT_TYPE.PT_PEN,
            maxCount: 1,
            POINTER_FEEDBACK_MODE.POINTER_FEEDBACK_INDIRECT);

        if (_device == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            _lastError = $"CreateSyntheticPointerDevice 失敗 (Win32 Error {err})。請確認系統為 Windows 10 1809+ / Windows 11。";
        }
        else
        {
            _lastError = null;
        }
    }

    public void HandlePacket(in PenPacket packet)
    {
        lock (_lock)
        {
            if (_disposed || _device == IntPtr.Zero)
                return;

            RecordPacketRate();

            var bounds = _config.TargetBounds;
            int width = Math.Max(1, bounds.Width);
            int height = Math.Max(1, bounds.Height);

            int screenX = bounds.Left + (int)Math.Round(packet.X * (width - 1));
            int screenY = bounds.Top + (int)Math.Round(packet.Y * (height - 1));

            bool isEraser = (packet.Flags & PenPacketFlags.Eraser) != 0;
            bool isBarrel = (packet.Flags & PenPacketFlags.Barrel) != 0;

            int tiltX = _config.InvertTiltX ? -packet.TiltX : packet.TiltX;
            int tiltY = _config.InvertTiltY ? -packet.TiltY : packet.TiltY;

            uint pressure = ComputeWindowsPressure(packet.Pressure, _config.PressureGamma);

            _lastX = screenX;
            _lastY = screenY;
            _lastTiltX = tiltX;
            _lastTiltY = tiltY;
            _lastEraser = isEraser;

            switch (packet.EventType)
            {
                case PenEventType.Hover:
                    HandleHover(screenX, screenY, tiltX, tiltY, isEraser, isBarrel);
                    break;

                case PenEventType.Down:
                    HandleDown(screenX, screenY, pressure, tiltX, tiltY, isEraser, isBarrel);
                    break;

                case PenEventType.Move:
                    HandleMove(screenX, screenY, pressure, tiltX, tiltY, isEraser, isBarrel);
                    break;

                case PenEventType.Up:
                    HandleUp(screenX, screenY, tiltX, tiltY, isEraser, isBarrel);
                    break;

                case PenEventType.Leave:
                    HandleLeave(screenX, screenY);
                    break;
            }
        }
    }

    public void ResetState()
    {
        lock (_lock)
        {
            if (_disposed || _device == IntPtr.Zero)
                return;

            HandleLeave(_lastX, _lastY);
            _packetsInWindow = 0;
            _packetsPerSecond = 0;
        }
    }

    public TelemetrySnapshot GetSnapshot(bool isConnected, string? clientAddress)
    {
        lock (_lock)
        {
            if (_rateClock.ElapsedMilliseconds >= 1000)
            {
                _packetsPerSecond = _packetsInWindow / (_rateClock.ElapsedMilliseconds / 1000.0);
                _packetsInWindow = 0;
                _rateClock.Restart();
            }

            string stateText = _state switch
            {
                InternalPenState.Down => _lastEraser ? "橡皮擦繪製中" : "筆尖繪製中",
                InternalPenState.Hover => "懸停追蹤中",
                _ => isConnected ? "已連線 (待機)" : "等待 iPad 連線"
            };

            return new TelemetrySnapshot
            {
                IsConnected = isConnected,
                ClientAddress = clientAddress,
                PenStateText = stateText,
                ScreenX = _lastX,
                ScreenY = _lastY,
                Pressure = _lastPressure,
                TiltX = _lastTiltX,
                TiltY = _lastTiltY,
                IsEraser = _lastEraser,
                PacketsPerSecond = _packetsPerSecond,
                LastError = _lastError
            };
        }
    }

    private void HandleHover(int x, int y, int tiltX, int tiltY, bool isEraser, bool isBarrel)
    {
        // If we somehow missed an Up event, lift cleanly first
        if (_state == InternalPenState.Down)
        {
            Inject(
                x, y,
                POINTER_FLAGS.INRANGE | POINTER_FLAGS.UP,
                BuildPenFlags(isEraser, isBarrel),
                PEN_MASK.TILT_X | PEN_MASK.TILT_Y,
                0, tiltX, tiltY);
            _state = InternalPenState.Hover;
        }

        _lastPressure = 0;
        Inject(
            x, y,
            POINTER_FLAGS.INRANGE | POINTER_FLAGS.UPDATE,
            BuildPenFlags(isEraser, isBarrel),
            PEN_MASK.TILT_X | PEN_MASK.TILT_Y,
            0, tiltX, tiltY);

        _state = InternalPenState.Hover;
    }

    private void HandleDown(int x, int y, uint pressure, int tiltX, int tiltY, bool isEraser, bool isBarrel)
    {
        uint effectivePressure = Math.Max(1u, pressure);
        _lastPressure = effectivePressure;

        // Avoid sending duplicate DOWN if already down
        POINTER_FLAGS actionFlag = _state == InternalPenState.Down
            ? POINTER_FLAGS.UPDATE
            : POINTER_FLAGS.DOWN;

        POINTER_FLAGS buttonFlag = isBarrel ? POINTER_FLAGS.SECONDBUTTON : POINTER_FLAGS.FIRSTBUTTON;

        Inject(
            x, y,
            POINTER_FLAGS.INRANGE | POINTER_FLAGS.INCONTACT | buttonFlag | actionFlag,
            BuildPenFlags(isEraser, isBarrel),
            PEN_MASK.PRESSURE | PEN_MASK.TILT_X | PEN_MASK.TILT_Y,
            effectivePressure, tiltX, tiltY);

        _state = InternalPenState.Down;
    }

    private void HandleMove(int x, int y, uint pressure, int tiltX, int tiltY, bool isEraser, bool isBarrel)
    {
        uint effectivePressure = Math.Max(1u, pressure);
        _lastPressure = effectivePressure;

        // If a Move arrives before Down, synthesize Down first
        POINTER_FLAGS actionFlag = _state == InternalPenState.Down
            ? POINTER_FLAGS.UPDATE
            : POINTER_FLAGS.DOWN;

        POINTER_FLAGS buttonFlag = isBarrel ? POINTER_FLAGS.SECONDBUTTON : POINTER_FLAGS.FIRSTBUTTON;

        Inject(
            x, y,
            POINTER_FLAGS.INRANGE | POINTER_FLAGS.INCONTACT | buttonFlag | actionFlag,
            BuildPenFlags(isEraser, isBarrel),
            PEN_MASK.PRESSURE | PEN_MASK.TILT_X | PEN_MASK.TILT_Y,
            effectivePressure, tiltX, tiltY);

        _state = InternalPenState.Down;
    }

    private void HandleUp(int x, int y, int tiltX, int tiltY, bool isEraser, bool isBarrel)
    {
        _lastPressure = 0;

        if (_state != InternalPenState.Down)
            return;

        // Lift pen back into hover range
        Inject(
            x, y,
            POINTER_FLAGS.INRANGE | POINTER_FLAGS.UP,
            BuildPenFlags(isEraser, isBarrel),
            PEN_MASK.TILT_X | PEN_MASK.TILT_Y,
            0, tiltX, tiltY);

        _state = InternalPenState.Hover;
    }

    private void HandleLeave(int x, int y)
    {
        _lastPressure = 0;

        if (_state == InternalPenState.Down)
        {
            Inject(x, y, POINTER_FLAGS.UP, PEN_FLAGS.NONE, PEN_MASK.NONE, 0, 0, 0);
            _state = InternalPenState.OutOfRange;
            return;
        }

        if (_state == InternalPenState.Hover)
        {
            // Dropping INRANGE exits hover proximity
            Inject(x, y, POINTER_FLAGS.UPDATE, PEN_FLAGS.NONE, PEN_MASK.NONE, 0, 0, 0);
            _state = InternalPenState.OutOfRange;
        }
    }

    private void Inject(
        int x,
        int y,
        POINTER_FLAGS pointerFlags,
        PEN_FLAGS penFlags,
        PEN_MASK penMask,
        uint pressure,
        int tiltX,
        int tiltY)
    {
        POINTER_TYPE_INFO item = default;
        item.type = POINTER_INPUT_TYPE.PT_PEN;

        ref POINTER_PEN_INFO pen = ref item.info.penInfo;
        pen.pointerInfo.pointerType = POINTER_INPUT_TYPE.PT_PEN;
        pen.pointerInfo.pointerId = PenPointerId;
        pen.pointerInfo.pointerFlags = pointerFlags;
        pen.pointerInfo.ptPixelLocation = new WIN32_POINT { X = x, Y = y };
        pen.penFlags = penFlags;
        pen.penMask = penMask;
        pen.pressure = pressure;
        pen.rotation = 0;
        pen.tiltX = Math.Clamp(tiltX, -90, 90);
        pen.tiltY = Math.Clamp(tiltY, -90, 90);

        _buffer[0] = item;

        bool ok = InjectSyntheticPointerInput(_device, _buffer, 1);
        if (!ok)
        {
            int err = Marshal.GetLastWin32Error();
            _lastError = $"InjectSyntheticPointerInput 失敗 (Win32 Error {err})";
        }
    }

    private static PEN_FLAGS BuildPenFlags(bool isEraser, bool isBarrel)
    {
        PEN_FLAGS flags = PEN_FLAGS.NONE;
        if (isEraser)
            flags |= PEN_FLAGS.ERASER | PEN_FLAGS.INVERTED;
        if (isBarrel)
            flags |= PEN_FLAGS.BARREL;
        return flags;
    }

    private static uint ComputeWindowsPressure(float rawPressure, double gamma)
    {
        if (rawPressure <= 0f)
            return 0;

        double curved = Math.Pow(Math.Clamp(rawPressure, 0f, 1f), gamma);
        return (uint)Math.Clamp(Math.Round(curved * 1024.0), 1, 1024);
    }

    private void RecordPacketRate()
    {
        _packetsInWindow++;
        if (_rateClock.ElapsedMilliseconds >= 1000)
        {
            _packetsPerSecond = _packetsInWindow / (_rateClock.ElapsedMilliseconds / 1000.0);
            _packetsInWindow = 0;
            _rateClock.Restart();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;

            if (_device != IntPtr.Zero)
            {
                HandleLeave(_lastX, _lastY);
                DestroySyntheticPointerDevice(_device);
                _device = IntPtr.Zero;
            }

            _disposed = true;
        }
    }
}
