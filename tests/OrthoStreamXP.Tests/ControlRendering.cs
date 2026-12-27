using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using SkiaSharp;

namespace OrthoStreamXP.Tests;

internal static class ControlRendering
{
    internal static Window Show(Control content, bool dark, int width, int height)
    {
        var window = new Window
        {
            Width = width, Height = height, Content = content,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
        };
        window.Show();
        window.UpdateLayout();
        Assert.Equal(window.RequestedThemeVariant, window.ActualThemeVariant);
        return window;
    }

    internal static SKBitmap Render(Control control, int scale = 1)
    {
        var size = new PixelSize(checked((int)Math.Ceiling(control.Bounds.Width * scale)),
            checked((int)Math.Ceiling(control.Bounds.Height * scale)));
        using var target = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
        target.Render(control);
        using var png = new MemoryStream();
        target.Save(png);
        png.Position = 0;
        SKBitmap? frame = SKBitmap.Decode(png);
        Assert.NotNull(frame);
        Assert.Equal(size.Width, frame.Width);
        Assert.Equal(size.Height, frame.Height);
        return frame;
    }

    internal static int Count(SKBitmap frame, PixelRect region, Func<SKColor, bool> predicate)
    {
        int count = 0;
        for (int y = region.Y; y < region.Bottom; y++)
            for (int x = region.X; x < region.Right; x++)
                if (predicate(frame.GetPixel(x, y))) count++;
        return count;
    }
}
