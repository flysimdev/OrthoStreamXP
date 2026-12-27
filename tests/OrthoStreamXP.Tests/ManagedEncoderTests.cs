using System.Diagnostics;
using OrthoStreamXP.Textures;

namespace OrthoStreamXP.Tests;

public sealed class ManagedEncoderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_unavailable_native_library_falls_back_to_managed_BC1(bool invalidLibrary)
    {
        const int width = 13, height = 7;
        const int topLength = 64;
        const string windowsLibrary = "ispc_texcomp.dll", macLibrary = "libispc_texcomp.dylib";
        using var tree = new TempTree();
        string probe = Path.Join(AppContext.BaseDirectory, "probe");
        foreach (string path in Directory.EnumerateFiles(probe, "*", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(path) is windowsLibrary or macLibrary) continue;
            string copy = tree.PathOf(Path.GetRelativePath(probe, path));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(path, copy);
        }

        Assert.Empty(Directory.EnumerateFiles(tree.Root, windowsLibrary, SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFiles(tree.Root, macLibrary, SearchOption.AllDirectories));
        if (invalidLibrary)
            tree.WriteText(OperatingSystem.IsMacOS() ? macLibrary : windowsLibrary, "Invalid native library");

        byte[] source = Gradient(width, height);
        string output = tree.PathOf("texture.dds");
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        start.ArgumentList.Add(tree.PathOf("OrthoStreamXP.InstanceProbe.dll"));
        start.ArgumentList.Add("bc1-fallback");
        start.ArgumentList.Add(tree.WriteBytes("source.rgb", source));
        start.ArgumentList.Add(output);
        using Process child = Process.Start(start) ?? throw new IOException("InstanceProbe did not start.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            Task<string> stdout = child.StandardOutput.ReadToEndAsync(deadline.Token);
            Task<string> stderr = child.StandardError.ReadToEndAsync(deadline.Token);
            await Task.WhenAll(child.WaitForExitAsync(deadline.Token), stdout, stderr);
            Assert.True(child.ExitCode == 0, $"InstanceProbe exited with {child.ExitCode}: {await stderr}");
            Assert.Equal("range-fit", (await stdout).Trim());
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await child.WaitForExitAsync(cleanup.Token);
            }
        }

        byte[] file = File.ReadAllBytes(output);
        Assert.Equal((width, height), Dds.ReadDimensions(output));
        var (decoded, decodedWidth, decodedHeight) = Dds.DecodeTopLevel(file);
        Assert.Equal((width, height), (decodedWidth, decodedHeight));
        Assert.Equal(Dds.HeaderSize + topLength + 16 + 8 + 8, file.Length);
        AssertQuality(source, decoded);

        byte[] blocks = new byte[topLength];
        Assert.Equal(topLength, Dds.EncodeRangeFit(source, width, height, blocks, offset: 0, workers: 1));
        Assert.Equal(blocks, file.AsSpan(Dds.HeaderSize, topLength));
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
