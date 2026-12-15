using System.Runtime.InteropServices;
using DrawingBitmap = System.Drawing.Bitmap;
using DrawingGraphics = System.Drawing.Graphics;
using DrawingRectangle = System.Drawing.Rectangle;

namespace iPadDrawboard.Host.Capture;

internal static class CursorOverlay
{
    private const uint CURSOR_SHOWING = 0x00000001;
    private const uint DI_NORMAL = 0x0003;

    public static void DrawCursorIfVisible(DrawingBitmap targetBitmap, DrawingRectangle captureBounds)
    {
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref ci))
            return;

        if ((ci.flags & CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero)
            return;

        int relX = ci.ptScreenPos.x - captureBounds.Left;
        int relY = ci.ptScreenPos.y - captureBounds.Top;

        // Quick bounds reject with margin for cursor size
        if (relX < -64 || relY < -64 || relX > captureBounds.Width + 64 || relY > captureBounds.Height + 64)
            return;

        IntPtr hIcon = CopyIcon(ci.hCursor);
        if (hIcon == IntPtr.Zero)
            return;

        try
        {
            if (GetIconInfo(hIcon, out ICONINFO iconInfo))
            {
                try
                {
                    int drawX = relX - iconInfo.xHotspot;
                    int drawY = relY - iconInfo.yHotspot;

                    using var g = DrawingGraphics.FromImage(targetBitmap);
                    IntPtr hdc = g.GetHdc();
                    try
                    {
                        DrawIconEx(hdc, drawX, drawY, hIcon, 0, 0, 0, IntPtr.Zero, DI_NORMAL);
                    }
                    finally
                    {
                        g.ReleaseHdc(hdc);
                    }
                }
                finally
                {
                    if (iconInfo.hbmMask != IntPtr.Zero) DeleteObject(iconInfo.hbmMask);
                    if (iconInfo.hbmColor != IntPtr.Zero) DeleteObject(iconInfo.hbmColor);
                }
            }
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public uint flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorInfo(ref CURSORINFO pci);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CopyIcon(IntPtr hIcon);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DrawIconEx(
        IntPtr hdc,
        int xLeft,
        int yTop,
        IntPtr hIcon,
        int cxWidth,
        int cyWidth,
        uint istepIfAniCur,
        IntPtr hbrFlickerFreeDraw,
        uint diFlags);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);
}
