using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using OrthoStreamXP.Gui;
using OrthoStreamXP.Tuning;
using SkiaSharp;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class ReportChartsTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Chart_draws_scales_speed_builds_and_critical_ticks_in_both_themes(bool dark) => fixture.Dispatch(() =>
    {
        var chart = new FlightChart { Width = 400, Height = 170 };
        var host = new Border { Child = chart };
        var window = ControlRendering.Show(host, dark, 400, 170);
        try
        {
            host.Resources["AccentFillColorDefaultBrush"] = Brushes.Red;
            host.Resources["SystemFillColorSuccessBrush"] = Brushes.Lime;
            host.Resources["SystemFillColorCriticalBrush"] = Brushes.Magenta;
            using var empty = ControlRendering.Render(chart);
            Assert.Equal((byte)0, empty.GetPixel(252, 144).Alpha);
            chart.Report = Report(Sample(0));
            using var singleton = ControlRendering.Render(chart);
            Assert.Equal((byte)0, singleton.GetPixel(252, 144).Alpha);

            chart.Report = Report(Sample(0), Sample(30, bytes: 30_000_000, built: 3),
                Sample(60, bytes: 60_000_000, built: 9, standIns: 4), Sample(90, bytes: 60_000_000, built: 15, standIns: 4));
            Assert.Equal(new double[] { 6, 9, 12 }, FlightChart.BuildsPerMinute(chart.Report).Select(item => item.PerMinute));
            Assert.Equal(new double[] { 8, 8, 0 }, chart.Report.Speed().Select(item => item.Mbits));
            using var frame = ControlRendering.Render(chart);
            Assert.True(IsRed(frame.GetPixel(200, 65)));
            Assert.InRange(frame.GetPixel(200, 65).Alpha, (byte)85, (byte)96);
            Assert.True(ControlRendering.Count(frame, new PixelRect(143, 71, 12, 8), c => c.Green > 230 && c.Red < 30) > 1);
            Assert.Equal(SKColors.Magenta, frame.GetPixel(252, 144));
            Assert.NotEqual(SKColors.Magenta, frame.GetPixel(356, 144));
            Assert.True(ControlRendering.Count(frame, new PixelRect(4, 0, 35, 25), c => c.Alpha > 80) > 10);

            Assert.True(chart.TryFindResource("TextFillColorSecondaryBrush", chart.ActualThemeVariant, out object? text));
            window.RequestedThemeVariant = dark ? ThemeVariant.Light : ThemeVariant.Dark;
            window.UpdateLayout();
            Assert.True(chart.TryFindResource("TextFillColorSecondaryBrush", chart.ActualThemeVariant, out object? switched));
            Assert.NotSame(text, switched);
            host.Resources["AccentFillColorDefaultBrush"] = Brushes.Blue;
            using var retina = ControlRendering.Render(chart, 2);
            Assert.True(retina.GetPixel(400, 130).Blue > 230);
            Assert.Equal(SKColors.Magenta, retina.GetPixel(504, 288));

            chart.Report = Report(Sample(0), Sample(0));
            Assert.Empty(FlightChart.BuildsPerMinute(chart.Report));
            using var repeated = ControlRendering.Render(chart);
            Assert.NotEqual(SKColors.Magenta, repeated.GetPixel(252, 144));
            chart.Width = 95;
            window.UpdateLayout();
            using var tiny = ControlRendering.Render(chart);
            Assert.Equal((byte)0, tiny.GetPixel(15, 30).Alpha);
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Route_draws_local_segments_cities_and_last_known_stand_ins_over_a_borrowed_backdrop(bool dark) => fixture.Dispatch(() =>
    {
        var map = new RouteMap { Width = 300, Height = 170 };
        var host = new Border { Child = map };
        var window = ControlRendering.Show(host, dark, 300, 170);
        try
        {
            host.Resources["AccentFillColorDefaultBrush"] = Brushes.Red;
            host.Resources["SystemFillColorSuccessBrush"] = Brushes.Lime;
            host.Resources["SystemFillColorCriticalBrush"] = Brushes.Magenta;
            host.Resources["TextFillColorPrimaryBrush"] = Brushes.Black;
            using var empty = ControlRendering.Render(map);
            Assert.Equal((byte)0, empty.GetPixel(150, 85).Alpha);

            map.Report = Report(Sample(0, 35.687, 139.749));
            using var parked = ControlRendering.Render(map);
            Assert.Equal(SKColors.Black, parked.GetPixel(150, 85));

            map.Report = Report(Sample(0, 35.687, 139), Sample(30, 35.687, 139.3),
                Sample(60, 34, null, standIns: 8), Sample(90, 35.687, 140.3, standIns: 8));
            var view = RouteView.For(map.Report)!.Value;
            int X(double lon) => (int)Math.Round((lon - view.West) / (view.East - view.West) * 300);
            using var route = ControlRendering.Render(map);
            Assert.Equal(SKColors.Lime, route.GetPixel(X(139), 85));
            Assert.Equal(SKColors.Black, route.GetPixel(X(140.3), 85));
            Assert.True(IsRed(route.GetPixel(X(139.15), 85)));
            SKColor marker = route.GetPixel(X(139.3), 85);
            Assert.True(marker.Red > 230 && marker.Blue > 180);
            Assert.False(IsRed(route.GetPixel(X(140.05), 85)));
            Assert.True(ControlRendering.Count(route, new PixelRect(X(139.749) + 5, 77, 32, 16), c => c.Alpha > 110) > 30);

            using var backdrop = UiBitmaps.FromBgra([0, 220, 0, 255, 220, 0, 0, 255, 220, 0, 0, 255, 0, 220, 0, 255], 2, 2, 8);
            map.Backdrop = backdrop;
            using var late = ControlRendering.Render(map);
            Assert.True(late.GetPixel(20, 20).Green > 190);
            Assert.True(late.GetPixel(280, 20).Blue > 190);
            Assert.InRange(late.GetPixel(0, 0).Alpha, (byte)0, (byte)5);
            Assert.Equal(SKColors.Lime, late.GetPixel(X(139), 85));
            map.Backdrop = null;
            using var reset = ControlRendering.Render(map);
            Assert.Equal(route.GetPixel(20, 20), reset.GetPixel(20, 20));
            using var pixels = backdrop.Lock();
            Assert.Equal(new PixelSize(2, 2), pixels.Size);
            map.Width = 1;
            window.UpdateLayout();
            using var tiny = ControlRendering.Render(map);
            Assert.Equal((byte)0, tiny.GetPixel(0, 85).Alpha);
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData(480, 60)]
    [InlineData(481, 300)]
    [InlineData(57601, 14400)]
    public void Time_labels_use_at_most_eight_intervals_when_the_table_allows(double seconds, double step) =>
        Assert.Equal(step, FlightChart.TimeStep(seconds));

    private static bool IsRed(SKColor color) => color.Red > 230 && color.Green < 30 && color.Blue < 30 && color.Alpha > 75;

    private static ReportSample Sample(double seconds, double? lat = null, double? lon = null, long bytes = 0,
        long built = 0, long standIns = 0) => new(seconds, lat, lon, null, 0, bytes, built, standIns);

    private static FlightReport Report(params ReportSample[] samples) =>
        new(DateTime.UnixEpoch, DateTime.UnixEpoch.AddSeconds(90), "Test", samples);
}
