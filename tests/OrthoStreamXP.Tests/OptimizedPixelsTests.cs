using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using OrthoStreamXP.Textures;
using SkiaSharp;

namespace OrthoStreamXP.Tests;

/// <summary>
/// The vectorised and banded pixel code makes the very bytes the plain code made before it: each is checked against a
/// copy of that code on random pictures of awkward sizes (tails shorter than a vector, rows shorter than the kernel).
/// </summary>
public sealed class OptimizedPixelsTests(ITestOutputHelper output)
{
    [Fact]
    public void A_byte_shuffle_zeros_every_out_of_range_lane()
    {
        output.WriteLine($"Process {RuntimeInformation.ProcessArchitecture}, Vector128={Vector128.IsHardwareAccelerated}, Vector256={Vector256.IsHardwareAccelerated}");
        Vector128<byte> lanes = Vector128.Create((byte)1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16);
        Vector128<byte> indices = Vector128.Create((byte)0, 15, 16, 17, 31, 127, 128, 255, 3, 4, 5, 255, 6, 7, 8, 255);
        Vector128<byte> expected = Vector128.Create((byte)1, 16, 0, 0, 0, 0, 0, 0, 4, 5, 6, 0, 7, 8, 9, 0);

        Assert.Equal(expected, Vector128.Shuffle(lanes, indices));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(13)]
    [InlineData(17)]
    public void Rgb_to_rgba_adds_opaque_alpha_and_repeats_edge_pixels(int width)
    {
        const int height = 3, firstY = 1, rows = 4;
        const byte guard = 0xA5;
        int paddedWidth = (width + 3) / 4 * 4;
        int length = paddedWidth * rows * 4;
        var rgb = new byte[width * height * 3];
        for (int i = 0; i < rgb.Length; i++)
            rgb[i] = (byte)(i + 1);
        var rgba = new byte[length + 11];
        rgba.AsSpan().Fill(guard);

        IspcBc1.ToRgba(rgb, width, height, firstY, rows, rgba, paddedWidth);

        for (int y = 0; y < rows; y++)
        for (int x = 0; x < paddedWidth; x++)
        {
            int source = (Math.Min(y + firstY, height - 1) * width + Math.Min(x, width - 1)) * 3;
            int target = (y * paddedWidth + x) * 4;
            Assert.True(rgb.AsSpan(source, 3).SequenceEqual(rgba.AsSpan(target, 3)), $"RGB at ({x}, {y})");
            Assert.Equal(255, rgba[target + 3]);
        }
        Assert.False(rgba.AsSpan(length).ContainsAnyExcept(guard));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(17)]
    [InlineData(65_536)]
    public void Rgba_to_rgb_drops_alpha_byte_for_byte(int pixels)
    {
        byte[] rgba = Random(pixels * 4, pixels);
        const int prefix = 5, suffix = 7;
        const byte guard = 0xA5;
        byte[] outputBuffer = new byte[prefix + pixels * 3 + suffix];
        outputBuffer.AsSpan().Fill(guard);
        Span<byte> rgb = outputBuffer.AsSpan(prefix, pixels * 3);

        Images.RgbaToRgb(rgba, rgb);

        for (int p = 0; p < pixels; p++)
        for (int c = 0; c < 3; c++)
            Assert.Equal(rgba[p * 4 + c], rgb[p * 3 + c]);
        Assert.False(outputBuffer.AsSpan(0, prefix).ContainsAnyExcept(guard));
        Assert.False(outputBuffer.AsSpan(prefix + rgb.Length).ContainsAnyExcept(guard));
    }

    [Theory]
    [InlineData(1, 1, 1.0, 4)]
    [InlineData(3, 1, 0.6, 1)]
    [InlineData(4, 63, 1.0, 4)]
    [InlineData(5, 3, 1.0, 4)]
    [InlineData(7, 64, 0.6, 1)]
    [InlineData(8, 65, 1.0, 4)]
    [InlineData(9, 131, 0.6, 4)]
    [InlineData(10, 1, 1.0, 1)]
    [InlineData(10, 65, 0.6, 4)]
    [InlineData(11, 9, 0.6, 4)]
    [InlineData(13, 63, 1.0, 1)]
    [InlineData(14, 64, 1.0, 4)]
    [InlineData(15, 65, 0.0, 4)]
    [InlineData(16, 65, 0.6, 4)]
    [InlineData(17, 131, 1.0, 1)]
    [InlineData(17, 131, 1.0, 4)]
    [InlineData(19, 70, 1.0, 4)]
    [InlineData(64, 64, 0.6, 4)]
    [InlineData(257, 131, 1.0, 4)]
    public void Sharpening_is_the_plain_unsharp_mask(int width, int height, double strength, int workers)
    {
        byte[] noise = Random(width * height * 3, width * 31 + height);
        byte[] extremes = new byte[noise.Length];
        for (int i = 0; i < extremes.Length; i += 3)
        {
            int pixel = i / 3;
            byte value = ((pixel / width + pixel % width) & 1) == 0 ? (byte)0 : (byte)255;
            extremes.AsSpan(i, 3).Fill(value);
        }

        foreach (byte[] picture in new[] { noise, extremes })
        {
            byte[] expected = (byte[])picture.Clone();
            PlainSharpening.Apply(expected, width, height, strength);

            Sharpening.Apply(picture, width, height, workers, strength);

            Assert.Equal(expected, picture);
        }
    }

    [Theory]
    [InlineData(64, 256, 256, 1)]
    [InlineData(64, 256, 256, 4)]
    [InlineData(100, 333, 333, 4)]
    [InlineData(256, 512, 32, 4)] // only the top rows
    [InlineData(300, 200, 200, 3)] // shrinking
    [InlineData(7, 1000, 1000, 2)]
    public void Banded_bicubic_is_the_whole_picture_bicubic(int from, int to, int rows, int workers)
    {
        byte[] source = Random(from * from * 3, from + to);

        byte[] banded = Images.ResizeBicubicTop(source, from, from, to, to, rows, workers);

        Assert.Equal(PlainBicubic.Top(source, from, from, to, to, rows), banded);
    }

    [Fact]
    public void A_tile_decodes_to_the_same_pixels_as_a_bitmap_does()
    {
        byte[] jpeg = Encode(Images.SyntheticTile(10, 20, 15), SKEncodedImageFormat.Jpeg);
        using SKBitmap bitmap = SKBitmap.Decode(jpeg);
        byte[] expected = new byte[Tiles.TileBytes];
        for (int i = 0; i < Tiles.TilePx * Tiles.TilePx; i++)
        {
            SKColor colour = bitmap.GetPixel(i % Tiles.TilePx, i / Tiles.TilePx);
            (expected[i * 3], expected[i * 3 + 1], expected[i * 3 + 2]) = (colour.Red, colour.Green, colour.Blue);
        }

        Assert.Equal(expected, Images.DecodeTile(jpeg));
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Png)]
    public void The_tile_check_passes_a_whole_tile(SKEncodedImageFormat format) =>
        Images.CheckTile(Encode(Images.SyntheticTile(3, 4, 14), format));

    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Png)]
    public void The_tile_check_rejects_a_truncated_tile(SKEncodedImageFormat format)
    {
        byte[] whole = Encode(Images.SyntheticTile(3, 4, 14), format);

        Assert.Throws<InvalidDataException>(() => Images.CheckTile(whole[..(whole.Length / 2)]));
    }

    [Fact]
    public void The_tile_check_rejects_an_error_page() =>
        Assert.Throws<InvalidDataException>(() => Images.CheckTile("<html>503 Service Unavailable</html>"u8.ToArray()));

    private static byte[] Random(int length, int seed)
    {
        byte[] bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static byte[] Encode(byte[] rgb, SKEncodedImageFormat format)
    {
        var info = new SKImageInfo(Tiles.TilePx, Tiles.TilePx, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var bitmap = new SKBitmap(info);
        Span<byte> rgba = System.Runtime.InteropServices.MemoryMarshal.CreateSpan(
            ref System.Runtime.InteropServices.MemoryMarshal.GetReference(bitmap.GetPixelSpan()), bitmap.ByteCount);
        for (int i = 0, o = 0; i < rgb.Length; i += 3, o += 4) (rgba[o], rgba[o + 1], rgba[o + 2], rgba[o + 3]) = (rgb[i], rgb[i + 1], rgb[i + 2], 255);
        using SKData data = bitmap.Encode(format, 90);
        return data.ToArray();
    }

    /// <summary>The unsharp mask as it was before vectorising, pixel by pixel.</summary>
    private static class PlainSharpening
    {
        private static readonly int[] Kernel = [5, 55, 248, 408, 248, 55, 5];

        public static void Apply(byte[] rgb, int width, int height, double strength)
        {
            int amount = (int)Math.Round(1.5 * strength * 256);
            byte[] luma = new byte[width * height];
            for (int i = 0; i < width * height; i++)
                luma[i] = (byte)((54 * rgb[i * 3] + 183 * rgb[i * 3 + 1] + 19 * rgb[i * 3 + 2] + 128) >> 8);
            int[] across = new int[width * height];
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int sum = 0;
                for (int k = 0; k < 7; k++) sum += Kernel[k] * luma[y * width + Math.Clamp(x - 3 + k, 0, width - 1)];
                across[y * width + x] = sum;
            }
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int blurred = 0;
                for (int k = 0; k < 7; k++) blurred += Kernel[k] * across[Math.Clamp(y - 3 + k, 0, height - 1) * width + x];
                int difference = (luma[y * width + x] << 20) - blurred;
                int delta = (int)(((long)difference * amount + (1L << 27)) >> 28);
                int at = (y * width + x) * 3;
                for (int c = 0; c < 3; c++) rgb[at + c] = (byte)Math.Clamp(rgb[at + c] + delta, 0, 255);
            }
        }
    }

    /// <summary>The Catmull-Rom resize as it was before banding: the whole picture stretched across, then down.</summary>
    private static class PlainBicubic
    {
        public static byte[] Top(byte[] src, int sw, int sh, int dw, int dh, int rows)
        {
            Weights(sw, dw, out int[] xi, out float[] xw);
            Weights(sh, dh, out int[] yi, out float[] yw);
            int sourceRows = yi[rows * 4 - 1] + 1;
            float[] tmp = new float[sourceRows * dw * 3];
            for (int row = 0; row < sourceRows; row++)
            for (int x = 0; x < dw; x++)
            {
                int b = x * 4, rowS = row * sw * 3, o = row * dw * 3 + x * 3;
                for (int c = 0; c < 3; c++)
                    tmp[o + c] = src[rowS + xi[b] * 3 + c] * xw[b] + src[rowS + xi[b + 1] * 3 + c] * xw[b + 1]
                                 + src[rowS + xi[b + 2] * 3 + c] * xw[b + 2] + src[rowS + xi[b + 3] * 3 + c] * xw[b + 3];
            }
            byte[] dst = new byte[dw * rows * 3];
            int stride = dw * 3;
            for (int outRow = 0; outRow < rows; outRow++)
            for (int i = 0; i < stride; i++)
            {
                int b = outRow * 4;
                float v = tmp[yi[b] * stride + i] * yw[b] + tmp[yi[b + 1] * stride + i] * yw[b + 1]
                          + tmp[yi[b + 2] * stride + i] * yw[b + 2] + tmp[yi[b + 3] * stride + i] * yw[b + 3];
                dst[outRow * stride + i] = (byte)(v < 0f ? 0 : v > 255f ? 255 : (int)(v + 0.5f));
            }
            return dst;
        }

        private static void Weights(int srcLen, int dstLen, out int[] idx, out float[] wt)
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
    }
}
