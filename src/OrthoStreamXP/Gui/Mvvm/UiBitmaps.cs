using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace OrthoStreamXP.Gui;

/// <summary>Creates UI-owned bitmaps from engine pixels. Raw sources use top-down rows with optional padding.</summary>
internal static class UiBitmaps
{
    public static WriteableBitmap FromBgra(ReadOnlySpan<byte> pixels, int width, int height, int stride, bool straightAlpha = false) =>
        Create(pixels, width, height, stride, PixelFormat.Bgra8888, straightAlpha, rgb: false);

    public static WriteableBitmap FromRgb(ReadOnlySpan<byte> pixels, int width, int height, int stride) =>
        Create(pixels, width, height, stride, PixelFormat.Rgba8888, straightAlpha: false, rgb: true);

    private static unsafe WriteableBitmap Create(ReadOnlySpan<byte> pixels, int width, int height, int stride,
        PixelFormat format, bool straightAlpha, bool rgb)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        int rowLength = checked(width * (rgb ? 3 : 4));
        ArgumentOutOfRangeException.ThrowIfLessThan(stride, rowLength);
        if (pixels.Length < checked((height - 1) * stride + rowLength))
            throw new ArgumentException("The source has fewer pixels than the dimensions require.", nameof(pixels));
        int outputLength = checked(width * 4);
        var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), format, AlphaFormat.Premul);
        try
        {
            using ILockedFramebuffer frame = bitmap.Lock();
            if (frame.Format != format || frame.RowBytes < outputLength || frame.Size != bitmap.PixelSize)
                throw new InvalidOperationException("The renderer returned an incompatible framebuffer.");
            for (int y = 0; y < height; ++y)
            {
                ReadOnlySpan<byte> source = pixels.Slice(checked(y * stride), rowLength);
                var output = new Span<byte>((void*)(frame.Address + checked(y * frame.RowBytes)), outputLength);
                if (rgb) ExpandRgb(source, output);
                else if (straightAlpha) PremultiplyBgra(source, output);
                else source.CopyTo(output);
            }
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private static void ExpandRgb(ReadOnlySpan<byte> source, Span<byte> output)
    {
        for (int x = 0, dest = 0; x < source.Length; x += 3, dest += 4)
        {
            source.Slice(x, 3).CopyTo(output.Slice(dest, 3));
            output[dest + 3] = 255;
        }
    }

    private static void PremultiplyBgra(ReadOnlySpan<byte> source, Span<byte> output)
    {
        for (int x = 0; x < source.Length; x += 4)
        {
            byte alpha = source[x + 3];
            output[x] = Premultiply(source[x], alpha);
            output[x + 1] = Premultiply(source[x + 1], alpha);
            output[x + 2] = Premultiply(source[x + 2], alpha);
            output[x + 3] = alpha;
        }

        static byte Premultiply(byte component, byte alpha) => (byte)((component * alpha + 127) / 255);
    }
}
