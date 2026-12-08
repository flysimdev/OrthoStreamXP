using System.Buffers;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SkiaSharp;

namespace OrthoStreamXP.Textures;

/// <summary>Tightly packed 8-bit RGB images (3 bytes per pixel, row-major) and the operations on them.</summary>
internal static class Images
{
    /// <summary>
    /// Decodes a JPEG/PNG/WebP image. Alpha is premultiplied away, i.e. composited over black,
    /// which is what drawing onto the former 24-bit GDI+ bitmap did.
    /// </summary>
    /// <param name="scale">Below 1: decode at about this fraction of the size, which a JPEG does far faster (1/2, 1/4, 1/8).</param>
    public static (byte[] Rgb, int Width, int Height) Decode(byte[] encoded, float scale = 1)
    {
        using SKBitmap bitmap = DecodeBitmap(encoded, scale);
        byte[] rgb = new byte[bitmap.Width * bitmap.Height * 3];
        ToRgb(bitmap, rgb);
        return (rgb, bitmap.Width, bitmap.Height);
    }

    private static SKBitmap DecodeBitmap(byte[] encoded, float scale)
    {
        using SKData data = SKData.CreateCopy(encoded);
        using SKCodec codec = SKCodec.Create(data) ?? throw new InvalidDataException("Not a decodable image");
        SKSizeI size = scale < 1 ? codec.GetScaledDimensions(scale) : codec.Info.Size;
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        var bitmap = new SKBitmap(info);
        SKCodecResult result = codec.GetPixels(info, bitmap.GetPixels());
        if (result == SKCodecResult.Success) return bitmap;
        bitmap.Dispose();
        throw new InvalidDataException($"Image decode failed: {result}");
    }

    /// <summary>A decoded bitmap's pixels as tightly packed RGB.</summary>
    private static void ToRgb(SKBitmap bitmap, Span<byte> rgb)
    {
        int width = bitmap.Width, height = bitmap.Height, rowBytes = bitmap.RowBytes;
        ReadOnlySpan<byte> rgba = bitmap.GetPixelSpan();
        for (int y = 0; y < height; y++)
            RgbaToRgb(rgba.Slice(y * rowBytes, width * 4), rgb.Slice(y * width * 3, width * 3));
    }

    /// <summary>
    /// RGBA pixels to RGB (alpha dropped), four pixels per 16-byte shuffle where the hardware has one; the same bytes as
    /// copying them one by one.
    /// </summary>
    internal static void RgbaToRgb(ReadOnlySpan<byte> rgba, Span<byte> rgb)
    {
        int pixels = rgba.Length / 4, p = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            // Each step writes 16 bytes of which 12 are its pixels: the last 4 are overwritten by the next step, so it
            // stops while a whole 16 still fit in the destination.
            Vector128<byte> drop = Vector128.Create((byte)0, 1, 2, 4, 5, 6, 8, 9, 10, 12, 13, 14, 255, 255, 255, 255);
            ref byte source = ref MemoryMarshal.GetReference(rgba);
            ref byte target = ref MemoryMarshal.GetReference(rgb);
            for (; p + 4 <= pixels && p * 3 + 16 <= rgb.Length; p += 4)
            {
                Vector128<byte> four = Vector128.LoadUnsafe(ref source, (nuint)(p * 4));
                Vector128.Shuffle(four, drop).StoreUnsafe(ref target, (nuint)(p * 3));
            }
        }
        for (; p < pixels; p++)
        {
            rgb[p * 3] = rgba[p * 4];
            rgb[p * 3 + 1] = rgba[p * 4 + 1];
            rgb[p * 3 + 2] = rgba[p * 4 + 2];
        }
    }

    /// <summary>
    /// The RGBA picture a thread decodes a 256 px tile into, kept for its next tile: a tile's 256 KB of native bitmap per
    /// decode otherwise, for every tile of every build. Pinned, as the decoder writes through a pointer.
    /// </summary>
    [ThreadStatic] private static byte[]? t_tileRgba;

    /// <summary>
    /// Decodes <paramref name="codec"/>'s picture at <paramref name="info"/> into <paramref name="rgba"/> (pinned, at least
    /// <paramref name="info"/>'s bytes); throws <see cref="InvalidDataException"/> as <see cref="DecodeBitmap"/> does.
    /// </summary>
    private static unsafe void DecodeInto(SKCodec codec, SKImageInfo info, byte[] rgba)
    {
        SKCodecResult result;
        fixed (byte* pixels = rgba) result = codec.GetPixels(info, (IntPtr)pixels);
        if (result != SKCodecResult.Success) throw new InvalidDataException($"Image decode failed: {result}");
    }

    /// <summary>Whether an image has any pixel that is not fully opaque (a JPEG never has; nothing is decoded for one).</summary>
    public static bool HasTransparentPixels(byte[] encoded)
    {
        using SKData data = SKData.CreateCopy(encoded);
        using SKCodec? codec = SKCodec.Create(data);
        if (codec is null || codec.Info.AlphaType == SKAlphaType.Opaque) return false;
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        if (codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success) return false;
        ReadOnlySpan<byte> rgba = bitmap.GetPixelSpan();
        for (int y = 0; y < info.Height; y++)
        {
            ReadOnlySpan<byte> row = rgba.Slice(y * bitmap.RowBytes, info.Width * 4);
            for (int i = 3; i < row.Length; i += 4)
                if (row[i] != 255) return true;
        }
        return false;
    }

    /// <summary>Decodes a source tile and makes sure it is 256x256 (providers occasionally send other sizes).</summary>
    public static byte[] DecodeTile(byte[] encoded)
    {
        byte[] rgb = new byte[Tiles.TileBytes];
        DecodeTileInto(encoded, rgb);
        return rgb;
    }

    /// <summary>
    /// <see cref="DecodeTile"/> into <paramref name="rgb"/> (at least <see cref="Tiles.TileBytes"/> long): no array of
    /// its own, except for a tile of another size, which is decoded whole and resized first.
    /// </summary>
    public static void DecodeTileInto(byte[] encoded, Span<byte> rgb)
    {
        if (rgb.Length < Tiles.TileBytes) throw new ArgumentException("The destination is smaller than a tile", nameof(rgb));
        using (SKData data = SKData.CreateCopy(encoded))
        using (SKCodec codec = SKCodec.Create(data) ?? throw new InvalidDataException("Not a decodable image"))
        {
            if (codec.Info.Width == Tiles.TilePx && codec.Info.Height == Tiles.TilePx)
            {
                // The usual tile: into the thread's own RGBA picture, no bitmap of its own.
                var info = new SKImageInfo(Tiles.TilePx, Tiles.TilePx, SKColorType.Rgba8888, SKAlphaType.Premul);
                byte[] rgba = t_tileRgba ??= GC.AllocateUninitializedArray<byte>(Tiles.TilePx * Tiles.TilePx * 4, pinned: true);
                DecodeInto(codec, info, rgba);
                RgbaToRgb(rgba, rgb[..Tiles.TileBytes]);
                return;
            }
        }
        using SKBitmap bitmap = DecodeBitmap(encoded, 1);
        byte[] whole = new byte[bitmap.Width * bitmap.Height * 3];
        ToRgb(bitmap, whole);
        Resize(whole, bitmap.Width, bitmap.Height, Tiles.TilePx, Tiles.TilePx, 1).CopyTo(rgb);
    }

    /// <summary>
    /// Throws <see cref="InvalidDataException"/> unless the bytes decode as a tile (error pages, truncated data); nothing is
    /// kept. A JPEG is decoded at 1/8 of its size: the decoder still reads and checks every compressed byte (a truncated
    /// or damaged file fails alike), it only leaves out most of the pixel arithmetic, which the build does when it uses
    /// the tile. Any other format is decoded whole.
    /// </summary>
    public static void CheckTile(byte[] encoded)
    {
        using SKData data = SKData.CreateCopy(encoded);
        using SKCodec codec = SKCodec.Create(data) ?? throw new InvalidDataException("Not a decodable image");
        SKSizeI size = codec.EncodedFormat == SKEncodedImageFormat.Jpeg ? codec.GetScaledDimensions(0.125f) : codec.Info.Size;
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        if (info.BytesSize <= Tiles.TilePx * Tiles.TilePx * 4)
        {
            DecodeInto(codec, info, t_tileRgba ??= GC.AllocateUninitializedArray<byte>(Tiles.TilePx * Tiles.TilePx * 4, pinned: true));
            return;
        }
        // A picture larger than a tile (a provider's odd size): decoded whole into a bitmap of its own, as before.
        using var bitmap = new SKBitmap(info);
        SKCodecResult result = codec.GetPixels(info, bitmap.GetPixels());
        if (result != SKCodecResult.Success) throw new InvalidDataException($"Image decode failed: {result}");
    }

    /// <summary>Box-halving while at least 2x too large, then bicubic for whatever ratio remains.</summary>
    public static byte[] Resize(byte[] src, int width, int height, int outWidth, int outHeight, int workers)
    {
        while (width >= outWidth * 2 && height >= outHeight * 2)
        {
            src = BoxHalf(src, width, height, workers);
            width >>= 1;
            height >>= 1;
        }
        return width == outWidth && height == outHeight ? src : ResizeBicubic(src, width, height, outWidth, outHeight, workers);
    }

    /// <summary>2x2 average; odd edges repeat their last row/column.</summary>
    public static byte[] BoxHalf(byte[] src, int w, int h, int workers)
    {
        byte[] dst = new byte[Math.Max(1, w >> 1) * Math.Max(1, h >> 1) * 3];
        BoxHalfInto(src, w, h, dst, workers);
        return dst;
    }

    /// <summary><see cref="BoxHalf"/> into <paramref name="dst"/>, which may be longer than the half-size image (a pooled array).</summary>
    public static void BoxHalfInto(byte[] src, int w, int h, byte[] dst, int workers)
    {
        int nw = Math.Max(1, w >> 1), nh = Math.Max(1, h >> 1);
        if (dst.Length < nw * nh * 3) throw new ArgumentException("The destination is smaller than the half-size image", nameof(dst));
        void Row(int ny)
        {
            int y0 = Math.Min(h - 1, ny * 2), y1 = Math.Min(h - 1, ny * 2 + 1);
            for (int nx = 0; nx < nw; nx++)
            {
                int x0 = Math.Min(w - 1, nx * 2), x1 = Math.Min(w - 1, nx * 2 + 1);
                int a = (y0 * w + x0) * 3, b = (y0 * w + x1) * 3, c = (y1 * w + x0) * 3, d = (y1 * w + x1) * 3, o = (ny * nw + nx) * 3;
                for (int k = 0; k < 3; k++) dst[o + k] = (byte)((src[a + k] + src[b + k] + src[c + k] + src[d + k] + 2) >> 2);
            }
        }
        if (workers <= 1 || nh < 64)
            for (int ny = 0; ny < nh; ny++) Row(ny);
        else
            Parallel.For(0, nh, new ParallelOptions { MaxDegreeOfParallelism = workers }, Row);
    }

    /// <summary>Parallel separable Catmull-Rom resampling (edges clamped).</summary>
    public static byte[] ResizeBicubic(byte[] src, int sw, int sh, int dw, int dh, int workers) =>
        ResizeBicubicTop(src, sw, sh, dw, dh, dh, workers);

    /// <summary>
    /// The top <paramref name="rows"/> rows of <see cref="ResizeBicubic"/>'s result, pixel for pixel, made from only the
    /// source rows they need.
    /// </summary>
    public static byte[] ResizeBicubicTop(byte[] src, int sw, int sh, int dw, int dh, int rows, int workers)
    {
        rows = Math.Clamp(rows, 1, dh);
        BicubicWeights(sw, dw, out int[] xi, out float[] xw);
        BicubicWeights(sh, dh, out int[] yi, out float[] yw);
        byte[] dst = new byte[dw * rows * 3];
        int stride = dw * 3, bands = (rows + BicubicBandRows - 1) / BicubicBandRows;

        // Band by band of output rows, each from the source rows it needs stretched across into a pooled buffer of its
        // own: a few MB that stay in the CPU's cache instead of one float picture of the whole (over 100 MB for 2048 ->
        // 4096) through main memory. Every value is the same arithmetic as before, so the result is the same bytes; the
        // few source rows two bands share are stretched by both.
        void Band(int band)
        {
            int first = band * BicubicBandRows, end = Math.Min(rows, first + BicubicBandRows);
            int low = yi[first * 4], high = yi[(end - 1) * 4 + 3]; // the indices only grow
            float[] tmp = ArrayPool<float>.Shared.Rent((high - low + 1) * stride);
            try
            {
                for (int row = low; row <= high; row++)
                {
                    int rowS = row * sw * 3, rowT = (row - low) * stride;
                    for (int x = 0; x < dw; x++)
                    {
                        int b = x * 4, p0 = rowS + xi[b] * 3, p1 = rowS + xi[b + 1] * 3, p2 = rowS + xi[b + 2] * 3, p3 = rowS + xi[b + 3] * 3, o = rowT + x * 3;
                        float w0 = xw[b], w1 = xw[b + 1], w2 = xw[b + 2], w3 = xw[b + 3];
                        for (int c = 0; c < 3; c++) tmp[o + c] = src[p0 + c] * w0 + src[p1 + c] * w1 + src[p2 + c] * w2 + src[p3 + c] * w3;
                    }
                }
                for (int outRow = first; outRow < end; outRow++)
                {
                    int b = outRow * 4, o = outRow * stride;
                    int r0 = (yi[b] - low) * stride, r1 = (yi[b + 1] - low) * stride, r2 = (yi[b + 2] - low) * stride, r3 = (yi[b + 3] - low) * stride;
                    float w0 = yw[b], w1 = yw[b + 1], w2 = yw[b + 2], w3 = yw[b + 3];
                    for (int i = 0; i < stride; i++)
                    {
                        float v = tmp[r0 + i] * w0 + tmp[r1 + i] * w1 + tmp[r2 + i] * w2 + tmp[r3 + i] * w3;
                        dst[o + i] = (byte)(v < 0f ? 0 : v > 255f ? 255 : (int)(v + 0.5f));
                    }
                }
            }
            finally
            {
                ArrayPool<float>.Shared.Return(tmp);
            }
        }
        if (workers <= 1 || bands == 1)
            for (int band = 0; band < bands; band++) Band(band);
        else
            Parallel.For(0, bands, new ParallelOptions { MaxDegreeOfParallelism = workers }, Band);
        return dst;
    }

    /// <summary>Output rows <see cref="ResizeBicubicTop"/> makes at a time from one buffer of stretched source rows.</summary>
    private const int BicubicBandRows = 64;

    private static void BicubicWeights(int srcLen, int dstLen, out int[] idx, out float[] wt)
    {
        idx = new int[dstLen * 4];
        wt = new float[dstLen * 4];
        double scale = (double)srcLen / dstLen;
        for (int i = 0; i < dstLen; i++)
        {
            double sx = (i + 0.5) * scale - 0.5;
            int ix = (int)Math.Floor(sx);
            float t = (float)(sx - ix), t2 = t * t, t3 = t2 * t;
            wt[i * 4] = -0.5f * t3 + t2 - 0.5f * t;
            wt[i * 4 + 1] = 1.5f * t3 - 2.5f * t2 + 1f;
            wt[i * 4 + 2] = -1.5f * t3 + 2f * t2 + 0.5f * t;
            wt[i * 4 + 3] = 0.5f * t3 - 0.5f * t2;
            for (int k = 0; k < 4; k++) idx[i * 4 + k] = Math.Clamp(ix - 1 + k, 0, srcLen - 1);
        }
    }

    /// <summary>Deterministic offline test imagery: smooth colour field plus hash noise, seamless across tiles.</summary>
    public static byte[] SyntheticTile(int x, int y, int zoom)
    {
        const int size = Tiles.TilePx;
        var pixels = new byte[size * size * 3];
        double k = 1.0 / (Math.Pow(2, Math.Max(0, zoom - 8)) * 40.0);
        for (int py = 0; py < size; py++)
        for (int px = 0; px < size; px++)
        {
            double gx = (double)x * size + px, gy = (double)y * size + py;
            double n = Math.Sin(gx * 12.9898 + gy * 78.233) * 43758.5453, noise = (n - Math.Floor(n)) * 0.15 * 255;
            int i = (py * size + px) * 3;
            pixels[i] = Channel(0.5 + 0.5 * Math.Sin(gx * k * 0.9 + gy * k * 0.4), noise);
            pixels[i + 1] = Channel(0.5 + 0.5 * Math.Sin(gx * k * 0.3 - gy * k * 1.1 + 1), noise);
            pixels[i + 2] = Channel(0.5 + 0.5 * Math.Cos(gx * k * 0.7 + gy * k * 0.8), noise);
        }
        return pixels;

        static byte Channel(double value, double noise) => (byte)Math.Clamp((int)Math.Round(value * 0.85 * 255 + noise), 0, 255);
    }
}
