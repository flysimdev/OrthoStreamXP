using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using OrthoStreamXP.Gui;
using SkiaSharp;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class GraticuleTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Grid_and_tags_follow_projection_zoom_and_live_theme(bool dark) => fixture.Dispatch(() =>
    {
        var grid = new Graticule { Projection = new MapProjection(-4, 2, 100, 1), Stroke = Brushes.Red };
        grid.Bind(Graticule.ForegroundProperty, grid.GetResourceObservable("TextFillColorPrimaryBrush"));
        grid.Bind(Graticule.LabelBackgroundProperty, grid.GetResourceObservable("SolidBackgroundFillColorBaseBrush"));
        var map = new ZoomPanel
        {
            ContentWidth = 800, ContentHeight = 400, MaxViewHeight = 400, Background = Brushes.White,
            Children = { grid },
        };
        var window = ControlRendering.Show(map, dark, 800, 400);
        try
        {
            Assert.False(grid.IsHitTestVisible);
            Assert.True(grid.TryFindResource("TextFillColorPrimaryBrush", grid.ActualThemeVariant, out object? ink));
            Assert.Same(ink, grid.Foreground);
            Assert.Contains("Inter", FontManager.Current.DefaultFontFamily.Name, StringComparison.OrdinalIgnoreCase);
            using var normal = ControlRendering.Render(map);
            using var retina = ControlRendering.Render(map, 2);
            Assert.True(RedLine(normal.GetPixel(100, 60)));
            Assert.True(RedLine(normal.GetPixel(500, 60)));
            Assert.True(RedLine(retina.GetPixel(201, 120)));
            Assert.Equal(SKColors.White, normal.GetPixel(12, 12));
            Assert.True(ControlRendering.Count(normal, new PixelRect(102, 2, 35, 17), c => c != SKColors.White) > 20);
            window.RequestedThemeVariant = dark ? ThemeVariant.Light : ThemeVariant.Dark;
            window.UpdateLayout();
            using var switched = ControlRendering.Render(map);
            Assert.NotEqual(
                ControlRendering.Count(normal, new PixelRect(105, 4, 28, 15), IsDark),
                ControlRendering.Count(switched, new PixelRect(105, 4, 28, 15), IsDark));

            grid.Projection = new MapProjection(-4.5, 2, 100, 1);
            using var shifted = ControlRendering.Render(map);
            Assert.Equal(SKColors.White, shifted.GetPixel(100, 60));
            Assert.True(RedLine(shifted.GetPixel(150, 60)));
            map.ZoomIn.Execute(null);
            window.UpdateLayout();
            using var zoomed = ControlRendering.Render(map);
            Assert.False(RedLine(zoomed.GetPixel(150, 60)));
            map.Children.Remove(grid);
            window.UpdateLayout();
            using var detached = ControlRendering.Render(map);
            Assert.Equal(SKColors.White, detached.GetPixel(150, 60));
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData(1, 10.5)]
    [InlineData(1.25, 10.9)]
    [InlineData(1.5, 10.5)]
    public void Snaps_the_line_leading_edge_at_fractional_scale(double scale, double expected) =>
        Assert.Equal(expected, MapDrawing.LineCenter(10.3, scale), 8);

    private static bool RedLine(SKColor color) => color.Red > 230 && color.Green is > 110 and < 175 && color.Blue == color.Green;

    private static bool IsDark(SKColor color) => color.Red < 110 && color.Green < 110 && color.Blue < 110;
}
