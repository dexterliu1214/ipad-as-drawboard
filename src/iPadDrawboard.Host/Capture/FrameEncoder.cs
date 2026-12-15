using System.Buffers.Binary;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using DrawingBitmap = System.Drawing.Bitmap;
using DrawingGraphics = System.Drawing.Graphics;
using DrawingPixelFormat = System.Drawing.Imaging.PixelFormat;
using DrawingRectangle = System.Drawing.Rectangle;
using DrawingUnit = System.Drawing.GraphicsUnit;

namespace iPadDrawboard.Host.Capture;

public sealed class FrameEncoder : IDisposable
{
    public const byte PacketTypeVideoFrame = 0x20;
    public const byte PacketTypeVideoAck = 0x21;
    public const int HeaderSize = 18;

    private readonly ImageCodecInfo _jpegCodec;
    private readonly MemoryStream _jpegStream = new(128 * 1024);

    private DrawingBitmap? _scratchBitmap;
    private int _scratchWidth;
    private int _scratchHeight;

    public FrameEncoder()
    {
        _jpegCodec = ImageCodecInfo.GetImageEncoders()
            .First(c => c.MimeType.Equals("image/jpeg", StringComparison.OrdinalIgnoreCase));
    }

    public (byte[] Packet, int OutputWidth, int OutputHeight) Encode(
        CapturedFrame frame,
        int maxWidth,
        int quality,
        uint frameSeq)
    {
        int srcFullW = frame.Bitmap.Width;
        int srcFullH = frame.Bitmap.Height;

        double scale = 1.0;
        if (maxWidth > 0 && srcFullW > maxWidth)
        {
            scale = (double)maxWidth / srcFullW;
        }

        int outFullW = Math.Max(2, (int)Math.Round(srcFullW * scale));
        int outFullH = Math.Max(2, (int)Math.Round(srcFullH * scale));

        int dstX, dstY, dstW, dstH;
        DrawingRectangle srcCrop;

        if (frame.IsFullFrame)
        {
            dstX = 0;
            dstY = 0;
            dstW = outFullW;
            dstH = outFullH;
            srcCrop = new DrawingRectangle(0, 0, srcFullW, srcFullH);
        }
        else
        {
            dstX = Math.Clamp((int)Math.Floor(frame.DirtyRect.Left * scale), 0, outFullW - 1);
            dstY = Math.Clamp((int)Math.Floor(frame.DirtyRect.Top * scale), 0, outFullH - 1);
            int dstRight = Math.Clamp((int)Math.Ceiling(frame.DirtyRect.Right * scale), dstX + 1, outFullW);
            int dstBottom = Math.Clamp((int)Math.Ceiling(frame.DirtyRect.Bottom * scale), dstY + 1, outFullH);
            dstW = dstRight - dstX;
            dstH = dstBottom - dstY;

            // Map back cleanly to source rect to avoid sub-pixel seams when scaling
            int sx = Math.Clamp((int)Math.Floor(dstX / scale), 0, srcFullW - 1);
            int sy = Math.Clamp((int)Math.Floor(dstY / scale), 0, srcFullH - 1);
            int sRight = Math.Clamp((int)Math.Ceiling(dstRight / scale), sx + 1, srcFullW);
            int sBottom = Math.Clamp((int)Math.Ceiling(dstBottom / scale), sy + 1, srcFullH);
            srcCrop = new DrawingRectangle(sx, sy, sRight - sx, sBottom - sy);
        }

        DrawingBitmap bitmapToEncode;
        if (Math.Abs(scale - 1.0) < 0.0001 && frame.IsFullFrame)
        {
            bitmapToEncode = frame.Bitmap;
        }
        else
        {
            EnsureScratchBitmap(dstW, dstH);
            using var g = DrawingGraphics.FromImage(_scratchBitmap!);
            g.CompositingMode = CompositingMode.SourceCopy;
            g.CompositingQuality = CompositingQuality.HighSpeed;
            g.SmoothingMode = SmoothingMode.None;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.InterpolationMode = scale < 0.99 ? InterpolationMode.Bilinear : InterpolationMode.NearestNeighbor;
            g.DrawImage(
                frame.Bitmap,
                new DrawingRectangle(0, 0, dstW, dstH),
                srcCrop,
                DrawingUnit.Pixel);
            bitmapToEncode = _scratchBitmap!;
        }

        _jpegStream.SetLength(0);
        _jpegStream.Position = HeaderSize;

        using var encParams = new EncoderParameters(1);
        encParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, Math.Clamp((long)quality, 45L, 95L));
        bitmapToEncode.Save(_jpegStream, _jpegCodec, encParams);

        byte[] packet = _jpegStream.ToArray();
        Span<byte> header = packet.AsSpan(0, HeaderSize);
        header[0] = PacketTypeVideoFrame;
        header[1] = frame.IsFullFrame ? (byte)0x01 : (byte)0x00;
        BinaryPrimitives.WriteUInt16LittleEndian(header.Slice(2, 2), (ushort)outFullW);
        BinaryPrimitives.WriteUInt16LittleEndian(header.Slice(4, 2), (ushort)outFullH);
        BinaryPrimitives.WriteUInt16LittleEndian(header.Slice(6, 2), (ushort)dstX);
        BinaryPrimitives.WriteUInt16LittleEndian(header.Slice(8, 2), (ushort)dstY);
        BinaryPrimitives.WriteUInt16LittleEndian(header.Slice(10, 2), (ushort)dstW);
        BinaryPrimitives.WriteUInt16LittleEndian(header.Slice(12, 2), (ushort)dstH);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(14, 4), frameSeq);

        return (packet, outFullW, outFullH);
    }

    private void EnsureScratchBitmap(int width, int height)
    {
        if (_scratchBitmap is not null && _scratchWidth == width && _scratchHeight == height)
            return;

        _scratchBitmap?.Dispose();
        _scratchBitmap = new DrawingBitmap(width, height, DrawingPixelFormat.Format24bppRgb);
        _scratchWidth = width;
        _scratchHeight = height;
    }

    public void Dispose()
    {
        _scratchBitmap?.Dispose();
        _scratchBitmap = null;
        _jpegStream.Dispose();
    }
}
