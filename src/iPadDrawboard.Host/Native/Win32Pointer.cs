using System.Runtime.InteropServices;

namespace iPadDrawboard.Host.Native;

internal static class Win32Pointer
{
    public enum POINTER_INPUT_TYPE : uint
    {
        PT_POINTER = 1,
        PT_TOUCH = 2,
        PT_PEN = 3,
        PT_MOUSE = 4,
        PT_TOUCHPAD = 5
    }

    public enum POINTER_FEEDBACK_MODE : uint
    {
        POINTER_FEEDBACK_DEFAULT = 1,
        POINTER_FEEDBACK_INDIRECT = 2,
        POINTER_FEEDBACK_NONE = 3
    }

    [Flags]
    public enum POINTER_FLAGS : uint
    {
        NONE = 0x00000000,
        NEW = 0x00000001,
        INRANGE = 0x00000002,
        INCONTACT = 0x00000004,
        FIRSTBUTTON = 0x00000010,
        SECONDBUTTON = 0x00000020,
        THIRDBUTTON = 0x00000040,
        FOURTHBUTTON = 0x00000080,
        FIFTHBUTTON = 0x00000100,
        PRIMARY = 0x00002000,
        CONFIDENCE = 0x00004000,
        CANCELED = 0x00008000,
        DOWN = 0x00010000,
        UPDATE = 0x00020000,
        UP = 0x00040000,
        WHEEL = 0x00080000,
        HWHEEL = 0x00100000,
        CAPTURECHANGED = 0x00200000,
        HASTRANSFORM = 0x00400000
    }

    [Flags]
    public enum PEN_FLAGS : uint
    {
        NONE = 0x00000000,
        BARREL = 0x00000001,
        INVERTED = 0x00000002,
        ERASER = 0x00000004
    }

    [Flags]
    public enum PEN_MASK : uint
    {
        NONE = 0x00000000,
        PRESSURE = 0x00000001,
        ROTATION = 0x00000002,
        TILT_X = 0x00000004,
        TILT_Y = 0x00000008
    }

    public enum POINTER_BUTTON_CHANGE_TYPE : int
    {
        NONE = 0,
        FIRSTBUTTON_DOWN = 1,
        FIRSTBUTTON_UP = 2,
        SECONDBUTTON_DOWN = 3,
        SECONDBUTTON_UP = 4,
        THIRDBUTTON_DOWN = 5,
        THIRDBUTTON_UP = 6,
        FOURTHBUTTON_DOWN = 7,
        FOURTHBUTTON_UP = 8,
        FIFTHBUTTON_DOWN = 9,
        FIFTHBUTTON_UP = 10
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WIN32_POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WIN32_RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINTER_INFO
    {
        public POINTER_INPUT_TYPE pointerType;
        public uint pointerId;
        public uint frameId;
        public POINTER_FLAGS pointerFlags;
        public IntPtr sourceDevice;
        public IntPtr hwndTarget;
        public WIN32_POINT ptPixelLocation;
        public WIN32_POINT ptHimetricLocation;
        public WIN32_POINT ptPixelLocationRaw;
        public WIN32_POINT ptHimetricLocationRaw;
        public uint dwTime;
        public uint historyCount;
        public int InputData;
        public uint dwKeyStates;
        public ulong PerformanceCount;
        public POINTER_BUTTON_CHANGE_TYPE ButtonChangeType;
    }

    // Included in the union so POINTER_TYPE_INFO matches the exact sizeof(POINTER_TYPE_INFO) in winuser.h
    [StructLayout(LayoutKind.Sequential)]
    public struct POINTER_TOUCH_INFO
    {
        public POINTER_INFO pointerInfo;
        public uint touchFlags;
        public uint touchMask;
        public WIN32_RECT rcContact;
        public WIN32_RECT rcContactRaw;
        public uint orientation;
        public uint pressure;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINTER_PEN_INFO
    {
        public POINTER_INFO pointerInfo;
        public PEN_FLAGS penFlags;
        public PEN_MASK penMask;
        public uint pressure; // 0..1024
        public uint rotation; // 0..359
        public int tiltX;     // -90..90
        public int tiltY;     // -90..90
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct POINTER_TYPE_INFO_UNION
    {
        [FieldOffset(0)]
        public POINTER_TOUCH_INFO touchInfo;

        [FieldOffset(0)]
        public POINTER_PEN_INFO penInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINTER_TYPE_INFO
    {
        public POINTER_INPUT_TYPE type;
        public POINTER_TYPE_INFO_UNION info;
    }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr CreateSyntheticPointerDevice(
        POINTER_INPUT_TYPE pointerType,
        uint maxCount,
        POINTER_FEEDBACK_MODE mode);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool InjectSyntheticPointerInput(
        IntPtr device,
        [In] POINTER_TYPE_INFO[] pointerInfo,
        uint count);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern void DestroySyntheticPointerDevice(IntPtr device);
}
