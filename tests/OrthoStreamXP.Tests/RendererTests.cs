using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class RendererTests(HeadlessSession fixture)
{
    [Fact]
    public Task Compiled_bindings_render_text_and_a_scaled_image_with_Skia() => fixture.Dispatch(() =>
    {
        using var pixels = new WriteableBitmap(new PixelSize(3, 2), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        var control = new RendererProbe { DataContext = new RendererProbeModel("Installed packages", pixels) };
        var window = new Window { Width = 240, Height = 120, Content = control };
        window.Show();
        try
        {
            Assert.Equal("Installed packages", control.FindControl<Button>("Caption")?.Content);
            Assert.Same(pixels, control.FindControl<Image>("Photo")?.Source);
            using var render = new RenderTargetBitmap(new PixelSize(240, 120));
            render.Render(window);
            using var png = new MemoryStream();
            render.Save(png);
            png.Position = 0;
            using var decoded = new Bitmap(png);
            Assert.Equal(new PixelSize(240, 120), decoded.PixelSize);
        }
        finally
        {
            window.Close();
        }
    });
}
