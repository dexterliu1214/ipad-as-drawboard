using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using DrawingBitmap = System.Drawing.Bitmap;
using DrawingPixelFormat = System.Drawing.Imaging.PixelFormat;
using DrawingRectangle = System.Drawing.Rectangle;

namespace iPadDrawboard.Host.Capture;

public sealed class CapturedFrame
{
    public required DrawingBitmap Bitmap { get; init; }
    public required DrawingRectangle DirtyRect { get; init; }
    public required bool IsFullFrame { get; init; }
    public required string EngineName { get; init; }
}

/// <summary>
/// Captures a target monitor region using DXGI Desktop Duplication (D3D11) as primary engine,
/// transparently falling back to fast Win32 GDI BitBlt when DXGI is unavailable (e.g. merged multi-monitor,
/// headless session, or hybrid-GPU restrictions). Performs fast 64-bit block diffing to emit minimal dirty rects.
/// </summary>
public sealed class ScreenCaptureEngine : IDisposable
{
    private const uint SRCCOPY = 0x00CC0020;
    private const int TileSize = 32;

    private DrawingRectangle _bounds;
    private bool _useDxgi;
    private bool _dxgiAttempted;
    private bool _hasPreviousFrame;

    // DXGI resources
    private ID3D11Device? _d3dDevice;
    private ID3D11DeviceContext? _d3dContext;
    private IDXGIOutputDuplication? _duplication;
    private ID3D11Texture2D? _stagingTexture;
    private DrawingRectangle _dxgiOutputBounds;

    // Reusable full-res current & previous frame buffers
    private DrawingBitmap? _currentBitmap;
    private byte[]? _previousPixels;
    private int _bufferWidth;
    private int _bufferHeight;

    public string EngineName => _useDxgi ? "DXGI" : "GDI";

    public void Configure(DrawingRectangle targetBounds)
    {
        if (targetBounds.Width <= 0 || targetBounds.Height <= 0)
            return;

        if (_bounds == targetBounds && _currentBitmap is not null)
            return;

        DisposeDxgi();
        DisposeBuffers();

        _bounds = targetBounds;
        _dxgiAttempted = false;
        _useDxgi = false;
        _hasPreviousFrame = false;

        EnsureBuffers(targetBounds.Width, targetBounds.Height);
        TryInitializeDxgi(targetBounds);
    }

    public void ForceKeyframe()
    {
        _hasPreviousFrame = false;
    }

    public CapturedFrame? CaptureNext(bool drawCursor, bool forceKeyframe, int timeoutMs = 16)
    {
        if (_currentBitmap is null || _previousPixels is null)
            return null;

        if (forceKeyframe)
        {
            _hasPreviousFrame = false;
        }

        bool captured = false;

        if (_useDxgi)
        {
            captured = TryCaptureDxgi(timeoutMs, out bool shouldReinit);
            if (shouldReinit)
            {
                DisposeDxgi();
                _useDxgi = false;
                // Attempt to reinitialize DXGI (e.g. after UAC or resolution switch)
                if (!TryInitializeDxgi(_bounds))
                {
                    // Fallback seamlessly to GDI
                    captured = CaptureGdi();
                }
                else
                {
                    captured = TryCaptureDxgi(timeoutMs, out _);
                }
            }
        }
        else
        {
            if (!_dxgiAttempted)
            {
                TryInitializeDxgi(_bounds);
            }
            captured = _useDxgi ? TryCaptureDxgi(timeoutMs, out _) : CaptureGdi();
        }

        if (!captured)
        {
            // When DXGI times out on static screen, still allow cursor movement updates if cursor changed
            if (!forceKeyframe && _hasPreviousFrame && !drawCursor)
                return null;

            if (!captured && !forceKeyframe)
                return null;

            // Force a fresh GDI grab if a keyframe was explicitly requested while DXGI timed out
            if (!CaptureGdi())
                return null;
        }

        if (drawCursor)
        {
            CursorOverlay.DrawCursorIfVisible(_currentBitmap, _bounds);
        }

        var diff = ComputeDirtyRectAndUpdatePrevious(_currentBitmap, _previousPixels, forceFull: !_hasPreviousFrame);
        _hasPreviousFrame = true;

        if (!diff.HasChanges)
            return null;

        return new CapturedFrame
        {
            Bitmap = _currentBitmap,
            DirtyRect = diff.DirtyRect,
            IsFullFrame = diff.IsFullFrame,
            EngineName = EngineName
        };
    }

    private void EnsureBuffers(int width, int height)
    {
        _bufferWidth = width;
        _bufferHeight = height;
        _currentBitmap = new DrawingBitmap(width, height, DrawingPixelFormat.Format32bppPArgb);
        _previousPixels = new byte[width * height * 4];
    }

    private bool TryInitializeDxgi(DrawingRectangle targetBounds)
    {
        _dxgiAttempted = true;
        DisposeDxgi();

        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();

            for (uint adapterIdx = 0; factory.EnumAdapters1(adapterIdx, out var adapter).Success; adapterIdx++)
            {
                using (adapter)
                {
                    for (uint outputIdx = 0; adapter.EnumOutputs(outputIdx, out var output).Success; outputIdx++)
                    {
                        using (output)
                        {
                            var coords = output.Description.DesktopCoordinates;
                            var outRect = new DrawingRectangle(
                                coords.Left,
                                coords.Top,
                                coords.Right - coords.Left,
                                coords.Bottom - coords.Top);

                            // DXGI Desktop Duplication works per single physical output
                            if (outRect != targetBounds)
                                continue;

                            FeatureLevel[] levels =
                            [
                                FeatureLevel.Level_11_1,
                                FeatureLevel.Level_11_0,
                                FeatureLevel.Level_10_1,
                                FeatureLevel.Level_10_0
                            ];

                            var createRes = D3D11.D3D11CreateDevice(
                                adapter,
                                DriverType.Unknown,
                                DeviceCreationFlags.BgraSupport,
                                levels,
                                out ID3D11Device? device,
                                out ID3D11DeviceContext? context);

                            if (createRes.Failure || device is null || context is null)
                            {
                                device?.Dispose();
                                context?.Dispose();
                                continue;
                            }

                            try
                            {
                                using var output1 = output.QueryInterface<IDXGIOutput1>();
                                var duplication = output1.DuplicateOutput(device);

                                var stagingDesc = new Texture2DDescription
                                {
                                    Width = (uint)outRect.Width,
                                    Height = (uint)outRect.Height,
                                    MipLevels = 1,
                                    ArraySize = 1,
                                    Format = Format.B8G8R8A8_UNorm,
                                    SampleDescription = new SampleDescription(1, 0),
                                    Usage = ResourceUsage.Staging,
                                    BindFlags = BindFlags.None,
                                    CPUAccessFlags = CpuAccessFlags.Read,
                                    MiscFlags = ResourceOptionFlags.None
                                };

                                var staging = device.CreateTexture2D(stagingDesc);

                                _d3dDevice = device;
                                _d3dContext = context;
                                _duplication = duplication;
                                _stagingTexture = staging;
                                _dxgiOutputBounds = outRect;
                                _useDxgi = true;
                                return true;
                            }
                            catch
                            {
                                device.Dispose();
                                context.Dispose();
                            }
                        }
                    }
                }
            }
        }
        catch
        {
            DisposeDxgi();
        }

        _useDxgi = false;
        return false;
    }

    private bool TryCaptureDxgi(int timeoutMs, out bool shouldReinit)
    {
        shouldReinit = false;
        if (_duplication is null || _d3dContext is null || _stagingTexture is null || _currentBitmap is null)
            return false;

        bool frameAcquired = false;
        try
        {
            var res = _duplication.AcquireNextFrame((uint)Math.Max(0, timeoutMs), out var frameInfo, out var desktopResource);

            if (res == Vortice.DXGI.ResultCode.WaitTimeout)
                return false;

            if (res == Vortice.DXGI.ResultCode.AccessLost || res.Failure || desktopResource is null)
            {
                shouldReinit = true;
                return false;
            }

            frameAcquired = true;

            using (desktopResource)
            using (var desktopTexture = desktopResource.QueryInterface<ID3D11Texture2D>())
            {
                _d3dContext.CopyResource(_stagingTexture, desktopTexture);
            }

            var mapped = _d3dContext.Map(_stagingTexture, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                CopyMappedToBitmap(mapped.DataPointer, (int)mapped.RowPitch, _currentBitmap);
            }
            finally
            {
                _d3dContext.Unmap(_stagingTexture, 0);
            }

            return true;
        }
        catch (SharpGen.Runtime.SharpGenException ex) when (ex.ResultCode == Vortice.DXGI.ResultCode.WaitTimeout)
        {
            return false;
        }
        catch
        {
            shouldReinit = true;
            return false;
        }
        finally
        {
            if (frameAcquired)
            {
                try { _duplication.ReleaseFrame(); } catch { }
            }
        }
    }

    private bool CaptureGdi()
    {
        if (_currentBitmap is null)
            return false;

        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
            return false;

        try
        {
            using var g = System.Drawing.Graphics.FromImage(_currentBitmap);
            IntPtr destDc = g.GetHdc();
            try
            {
                return BitBlt(
                    destDc,
                    0,
                    0,
                    _bounds.Width,
                    _bounds.Height,
                    screenDc,
                    _bounds.Left,
                    _bounds.Top,
                    SRCCOPY);
            }
            finally
            {
                g.ReleaseHdc(destDc);
            }
        }
        catch
        {
            return false;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static unsafe void CopyMappedToBitmap(IntPtr srcPtr, int srcPitch, DrawingBitmap destBitmap)
    {
        int w = destBitmap.Width;
        int h = destBitmap.Height;
        var rect = new DrawingRectangle(0, 0, w, h);
        var bmpData = destBitmap.LockBits(rect, ImageLockMode.WriteOnly, destBitmap.PixelFormat);
        try
        {
            byte* src = (byte*)srcPtr;
            byte* dst = (byte*)bmpData.Scan0;
            int dstPitch = bmpData.Stride;
            int rowBytes = w * 4;

            for (int y = 0; y < h; y++)
            {
                Buffer.MemoryCopy(src + (long)y * srcPitch, dst + (long)y * dstPitch, dstPitch, rowBytes);
            }
        }
        finally
        {
            destBitmap.UnlockBits(bmpData);
        }
    }

    private readonly record struct DiffResult(bool HasChanges, bool IsFullFrame, DrawingRectangle DirtyRect);

    private static unsafe DiffResult ComputeDirtyRectAndUpdatePrevious(
        DrawingBitmap currentBitmap,
        byte[] previousPixels,
        bool forceFull)
    {
        int w = currentBitmap.Width;
        int h = currentBitmap.Height;
        int rowBytes = w * 4;

        var fullRect = new DrawingRectangle(0, 0, w, h);
        var bmpData = currentBitmap.LockBits(fullRect, ImageLockMode.ReadOnly, currentBitmap.PixelFormat);

        try
        {
            byte* currBase = (byte*)bmpData.Scan0;
            int stride = bmpData.Stride;

            fixed (byte* prevBase = previousPixels)
            {
                if (forceFull)
                {
                    for (int y = 0; y < h; y++)
                    {
                        Buffer.MemoryCopy(currBase + (long)y * stride, prevBase + (long)y * rowBytes, rowBytes, rowBytes);
                    }
                    return new DiffResult(true, true, fullRect);
                }

                int minX = w;
                int minY = h;
                int maxX = -1;
                int maxY = -1;

                // Compare in 32x32 tiles using 64-bit (2 pixels at a time) comparisons
                for (int ty = 0; ty < h; ty += TileSize)
                {
                    int tileBottom = Math.Min(ty + TileSize, h);
                    for (int tx = 0; tx < w; tx += TileSize)
                    {
                        int tileRight = Math.Min(tx + TileSize, w);
                        int tilePixels = tileRight - tx;
                        bool tileDirty = false;

                        for (int y = ty; y < tileBottom && !tileDirty; y++)
                        {
                            byte* cRow = currBase + (long)y * stride + tx * 4;
                            byte* pRow = prevBase + (long)y * rowBytes + tx * 4;

                            int pairs = tilePixels >> 1;
                            ulong* c64 = (ulong*)cRow;
                            ulong* p64 = (ulong*)pRow;
                            for (int i = 0; i < pairs; i++)
                            {
                                if (c64[i] != p64[i])
                                {
                                    tileDirty = true;
                                    break;
                                }
                            }

                            if (!tileDirty && (tilePixels & 1) != 0)
                            {
                                int lastOffset = (tilePixels - 1) * 4;
                                if (*(uint*)(cRow + lastOffset) != *(uint*)(pRow + lastOffset))
                                {
                                    tileDirty = true;
                                }
                            }
                        }

                        if (tileDirty)
                        {
                            if (tx < minX) minX = tx;
                            if (ty < minY) minY = ty;
                            if (tileRight > maxX) maxX = tileRight;
                            if (tileBottom > maxY) maxY = tileBottom;

                            // Update previous buffer for this dirty tile
                            int copyBytes = tilePixels * 4;
                            for (int y = ty; y < tileBottom; y++)
                            {
                                Buffer.MemoryCopy(
                                    currBase + (long)y * stride + tx * 4,
                                    prevBase + (long)y * rowBytes + tx * 4,
                                    copyBytes,
                                    copyBytes);
                            }
                        }
                    }
                }

                if (maxX < 0 || maxY < 0)
                    return new DiffResult(false, false, DrawingRectangle.Empty);

                // Pad slightly to keep JPEG block boundaries crisp
                const int pad = 8;
                minX = Math.Max(0, minX - pad);
                minY = Math.Max(0, minY - pad);
                maxX = Math.Min(w, maxX + pad);
                maxY = Math.Min(h, maxY + pad);

                var dirty = new DrawingRectangle(minX, minY, maxX - minX, maxY - minY);
                double areaRatio = (double)(dirty.Width * (long)dirty.Height) / (w * (long)h);
                bool promoteToFull = areaRatio >= 0.55;

                return new DiffResult(true, promoteToFull, promoteToFull ? fullRect : dirty);
            }
        }
        finally
        {
            currentBitmap.UnlockBits(bmpData);
        }
    }

    private void DisposeDxgi()
    {
        _stagingTexture?.Dispose();
        _stagingTexture = null;
        _duplication?.Dispose();
        _duplication = null;
        _d3dContext?.Dispose();
        _d3dContext = null;
        _d3dDevice?.Dispose();
        _d3dDevice = null;
    }

    private void DisposeBuffers()
    {
        _currentBitmap?.Dispose();
        _currentBitmap = null;
        _previousPixels = null;
        _bufferWidth = 0;
        _bufferHeight = 0;
    }

    public void Dispose()
    {
        DisposeDxgi();
        DisposeBuffers();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(
        IntPtr hdcDest,
        int xDest,
        int yDest,
        int width,
        int height,
        IntPtr hdcSrc,
        int xSrc,
        int ySrc,
        uint rop);
}
