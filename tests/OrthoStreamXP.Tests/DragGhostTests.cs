using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using OrthoStreamXP.Gui;
using SkiaSharp;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class DragGhostTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public Task Scrolled_row_snapshot_has_local_pixels_and_the_adorner_passes_through_clicks(bool dark, int scale) => fixture.Dispatch(() =>
    {
        var row = new Grid { Width = 160, Height = 46, ColumnDefinitions = new ColumnDefinitions("*,*") };
        var red = new Border { Background = Brushes.Red };
        var blue = new Border { Background = Brushes.Blue };
        Grid.SetColumn(blue, 1);
        row.Children.Add(red);
        row.Children.Add(blue);
        var scroller = new ScrollViewer
        {
            Height = 110,
            Content = new StackPanel { Children = { new Border { Height = 90 }, row, new Border { Height = 150 } } },
        };
        int clicks = 0;
        var button = new Button
        {
            Content = "Below the ghost", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
        };
        button.Click += (_, _) => clicks++;
        var page = new StackPanel { Margin = new Thickness(30, 32, 0, 0), Children = { scroller, button } };
        var window = ControlRendering.Show(page, dark, 400, 240);
        try
        {
            scroller.Offset = new Vector(0, 65);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var layer = AdornerLayer.GetAdornerLayer(page);
            Assert.NotNull(layer);
            int originalCount = layer.Children.Count;
            Assert.Null(DragGhost.TryCreate(page, new Border()));
            Assert.Null(DragGhost.TryCreate(new Border(), row));

            using var ghost = DragGhost.TryCreate(page, row, scale);
            Assert.NotNull(ghost);
            Assert.Equal(originalCount + 1, layer.Children.Count);
            var image = Assert.IsType<Image>(layer.Children[^1]);
            var snapshot = Assert.IsType<RenderTargetBitmap>(ghost.Snapshot);
            Assert.Equal(new PixelSize(160 * scale, 46 * scale), snapshot.PixelSize);
            Assert.Equal(0.92, image.Opacity, 8);
            var shadow = Assert.IsType<DropShadowEffect>(image.Effect);
            Assert.Equal(18, shadow.BlurRadius);
            Assert.Equal(4, shadow.OffsetY);
            Assert.Equal(0.35, shadow.Opacity);
            using var png = new MemoryStream();
            snapshot.Save(png);
            using SKBitmap? decoded = SKBitmap.Decode(png.ToArray());
            Assert.NotNull(decoded);
            Assert.Equal(SKColors.Red, decoded.GetPixel(20 * scale, 12 * scale));
            Assert.Equal(SKColors.Blue, decoded.GetPixel(120 * scale, 12 * scale));

            var at = new Point(24, 116);
            ghost.MoveTo(at);
            Point layerPoint = page.TranslatePoint(at, layer)!.Value;
            Assert.Equal(layerPoint.X, Canvas.GetLeft(image), 8);
            Assert.Equal(layerPoint.Y, Canvas.GetTop(image), 8);
            ghost.MoveTo(at + new Vector(0, 10));
            Assert.Equal(layerPoint.X, Canvas.GetLeft(image), 8);
            Assert.Equal(layerPoint.Y + 10, Canvas.GetTop(image), 8);
            window.UpdateLayout();
            Assert.False(image.IsHitTestVisible);
            using var rendered = ControlRendering.Render(window, scale);
            Point left = page.TranslatePoint(at + new Vector(25, 23), window)!.Value;
            Point right = page.TranslatePoint(at + new Vector(130, 23), window)!.Value;
            Assert.True(rendered.GetPixel((int)(left.X * scale), (int)(left.Y * scale)).Red > 200);
            Assert.True(rendered.GetPixel((int)(right.X * scale), (int)(right.Y * scale)).Blue > 200);
            Point hit = page.TranslatePoint(new Point(36, 134), window)!.Value;
            window.MouseDown(hit, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(hit, MouseButton.Left, RawInputModifiers.None);
            Assert.Equal(1, clicks);

            ghost.Dispose();
            ghost.Dispose();
            Assert.Null(image.Source);
            Assert.Equal(originalCount, layer.Children.Count);
        }
        finally
        {
            window.Close();
        }
    });
}
