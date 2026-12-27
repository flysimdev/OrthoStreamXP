using OrthoStreamXP.Textures;

namespace OrthoStreamXP.Tests;

public sealed class ManagedEncoderTests
{
    [Fact]
    public void The_missing_native_library_falls_back_to_managed_BC1()
    {
        if (OperatingSystem.IsWindows() && File.Exists(Path.Join(AppContext.BaseDirectory, "ispc_texcomp.dll")))
        {
            Assert.True(IspcBc1.IsAvailable);
            return;
        }

        Assert.False(IspcBc1.IsAvailable);
        Assert.Equal("range-fit", Dds.Encoder);
        const int width = 13, height = 7;
        byte[] source = Gradient(width, height);
        byte[] file = Dds.Encode(source, width, height, workers: 1, out _, out _);
        using var tree = new TempTree();

        Assert.Equal((width, height), Dds.ReadDimensions(tree.WriteBytes("texture.dds", file)));
        var (decoded, decodedWidth, decodedHeight) = Dds.DecodeTopLevel(file);
        Assert.Equal((width, height), (decodedWidth, decodedHeight));
        Assert.Equal(Dds.HeaderSize + 64 + 16 + 8 + 8, file.Length);
        AssertQuality(source, decoded);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(8, 4)]
    [InlineData(13, 7)]
    public void The_managed_encoder_round_trips_BC1_blocks_at_the_requested_size(int width, int height)
    {
        byte[] source = Gradient(width, height);
        var blocks = new byte[((width + 3) / 4) * ((height + 3) / 4) * 8];

        Assert.Equal(blocks.Length, Dds.EncodeRangeFit(source, width, height, blocks, offset: 0, workers: 1));

        AssertQuality(source, Dds.DecodeLevel(blocks, width, height));
    }

    [Fact]
    public void Skia_decodes_an_opaque_RGB_PNG()
    {
        // A 2x1 RGB PNG containing two distinct opaque pixels.
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAIAAAB7QOjdAAAAD0lEQVR4nGPg9Zh9tkQTAAehAltG2uiGAAAAAElFTkSuQmCC");
        var (rgb, width, height) = Images.Decode(png);

        Assert.Equal((2, 1), (width, height));
        Assert.Equal(new byte[] { 13, 72, 155, 205, 116, 41 }, rgb);
    }

    private static byte[] Gradient(int width, int height)
    {
        var rgb = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int i = (y * width + x) * 3;
            rgb[i] = (byte)(48 + x * 4);
            rgb[i + 1] = (byte)(112 + y * 3);
            rgb[i + 2] = 80;
        }
        return rgb;
    }

    private static void AssertQuality(byte[] source, byte[] decoded)
    {
        Assert.Equal(source.Length, decoded.Length);
        double squares = 0;
        for (int i = 0; i < source.Length; i++)
        {
            double error = source[i] - decoded[i];
            squares += error * error;
        }

        double psnr = 10 * Math.Log10(255.0 * 255.0 * decoded.Length / squares);
        Assert.True(psnr >= 33, $"BC1 PSNR was {psnr:F2} dB");
    }
}
