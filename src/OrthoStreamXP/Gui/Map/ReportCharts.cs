using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using OrthoStreamXP.Tuning;

namespace OrthoStreamXP.Gui;

/// <summary>Brushes and text for the report drawings, from the window's theme.</summary>
internal abstract class ReportDrawing : Control
{
    public static readonly StyledProperty<FlightReport?> ReportProperty =
        AvaloniaProperty.Register<ReportDrawing, FlightReport?>(nameof(Report));

    static ReportDrawing() => AffectsRender<ReportDrawing>(ReportProperty);

    protected ReportDrawing()
    {
        ResourcesChanged += (_, _) => InvalidateVisual();
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    public FlightReport? Report
    {
        get => GetValue(ReportProperty);
        set => SetValue(ReportProperty, value);
    }

    protected IBrush ThemeBrush(string key, Color fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out object? value) && value is IBrush brush
            ? brush : new ImmutableSolidColorBrush(fallback);

    protected IBrush Accent => ThemeBrush("AccentFillColorDefaultBrush", Colors.SteelBlue);
    protected IBrush Text => ThemeBrush("TextFillColorSecondaryBrush", Colors.Gray);
    protected IBrush Grid => ThemeBrush("CardStrokeColorDefaultBrush", Color.FromArgb(40, 128, 128, 128));
    protected IBrush Builds => ThemeBrush("SystemFillColorSuccessBrush", Colors.SeaGreen);
    protected IBrush StandIns => ThemeBrush("SystemFillColorCriticalBrush", Colors.IndianRed);

    protected FormattedText Label(string text) => MapDrawing.Text(text, 11, Text, CultureInfo.CurrentCulture);
}

/// <summary>
/// The session over time: download speed (filled, left scale), textures built a minute (line, right scale), and a red
/// mark under each moment X-Plane's reads got stand-ins.
/// </summary>
internal sealed class FlightChart : ReportDrawing
{
    public override void Render(DrawingContext dc)
    {
        base.Render(dc);
        var rect = new Rect(Bounds.Size);
        if (!MapDrawing.HasArea(rect.Size)) return;
        if (Report is not { Samples.Count: > 1 } report) return;
        const double left = 44, right = 44, top = 8, bottom = 22, marks = 8;
        double width = rect.Width - left - right, height = rect.Height - top - bottom - marks;
        if (width <= 10 || height <= 10) return;
        using var clip = dc.PushClip(rect);
        double end = Math.Max(1, report.Samples[^1].Seconds);
        double X(double seconds) => left + seconds / end * width;

        var speed = report.Speed().ToList();
        double topSpeed = Math.Max(1, speed.Max(s => s.Mbits));
        var builds = BuildsPerMinute(report).ToList();
        double topBuilds = Math.Max(1, builds.Count == 0 ? 1 : builds.Max(b => b.PerMinute));

        // Grid and scales.
        var gridPen = new Pen(Grid, 1);
        for (int i = 0; i <= 4; i++)
        {
            double y = top + height * i / 4;
            dc.DrawLine(gridPen, new Point(left, y), new Point(left + width, y));
            dc.DrawText(Label((topSpeed * (4 - i) / 4).ToString("0", CultureInfo.CurrentCulture)), new Point(4, y - 7));
            dc.DrawText(Label((topBuilds * (4 - i) / 4).ToString("0", CultureInfo.CurrentCulture)), new Point(left + width + 6, y - 7));
        }
        dc.DrawText(Label("Mbit/s"), new Point(4, top + height + 4));
        FormattedText perMinute = Label("built/min");
        dc.DrawText(perMinute, new Point(rect.Width - perMinute.Width - 2, top + height + 4));
        double step = TimeStep(end);
        double lastRight = double.NegativeInfinity;
        for (double s = 0; s <= end; s += step)
        {
            FormattedText label = Label(s == 0 ? "0" : $"{s / 60:0} min");
            double x = Math.Max(0, Math.Min(X(s) - label.Width / 2, rect.Width - label.Width));
            if (x < lastRight + 6) continue;
            dc.DrawText(label, new Point(x, top + height + marks + 6));
            lastRight = x + label.Width;
        }

        // Download speed, filled.
        var area = new StreamGeometry();
        using (StreamGeometryContext g = area.Open())
        {
            g.BeginFigure(new Point(X(report.Samples[0].Seconds), top + height), true);
            foreach (var (seconds, mbits) in speed) g.LineTo(new Point(X(seconds), top + height - mbits / topSpeed * height));
            g.LineTo(new Point(X(speed[^1].Seconds), top + height));
            g.EndFigure(isClosed: true);
        }
        IBrush accent = Accent;
        using (dc.PushOpacity(0.35)) dc.DrawGeometry(accent, null, area);
        dc.DrawGeometry(null, new Pen(accent, 1.2), area);

        // Textures built a minute.
        if (builds.Count > 1)
        {
            var line = new StreamGeometry();
            using (StreamGeometryContext g = line.Open())
            {
                g.BeginFigure(new Point(X(builds[0].Seconds), top + height - builds[0].PerMinute / topBuilds * height), false);
                foreach (var (seconds, perMin) in builds.Skip(1)) g.LineTo(new Point(X(seconds), top + height - perMin / topBuilds * height));
                g.EndFigure(isClosed: false);
            }
            dc.DrawGeometry(null, new Pen(Builds, 1.6), line);
        }

        // Stand-ins: a mark under each moment they happened.
        var markPen = new Pen(StandIns, 2);
        for (int i = 1; i < report.Samples.Count; i++)
            if (report.Samples[i].StandIns > report.Samples[i - 1].StandIns)
                dc.DrawLine(markPen, new Point(X(report.Samples[i].Seconds), top + height + 1), new Point(X(report.Samples[i].Seconds), top + height + marks));
    }

    /// <summary>Textures built a minute, over the minute before each sample.</summary>
    internal static IEnumerable<(double Seconds, double PerMinute)> BuildsPerMinute(FlightReport report)
    {
        IReadOnlyList<ReportSample> s = report.Samples;
        for (int i = 0, j = 0; i < s.Count; i++)
        {
            while (j < i && s[i].Seconds - s[j].Seconds > 60) j++;
            if (i > j && s[i].Seconds > s[j].Seconds) yield return (s[i].Seconds, (s[i].Builds - s[j].Builds) * 60 / (s[i].Seconds - s[j].Seconds));
        }
    }

    private static readonly double[] TimeSteps = [60, 300, 600, 900, 1800, 3600, 7200];

    internal static double TimeStep(double seconds) => TimeSteps.FirstOrDefault(step => seconds / step <= 8, 14400);
}

/// <summary>
/// The route flown, north up, over a picture of the place from the cache's low-zoom base, with the cities around it:
/// a green dot at the start, a dark one at the end, and a red dot where X-Plane's reads got stand-ins (bigger for more).
/// </summary>
internal sealed class RouteMap : ReportDrawing
{
    public static readonly StyledProperty<IImage?> BackdropProperty =
        AvaloniaProperty.Register<RouteMap, IImage?>(nameof(Backdrop));

    private static readonly IBrush CityTag = new ImmutableSolidColorBrush(Color.FromArgb(0xAA, 0, 0, 0));

    static RouteMap() => AffectsRender<RouteMap>(BackdropProperty);

    /// <summary>The borrowed backdrop for <see cref="RouteView.For"/>'s piece of the globe.</summary>
    public IImage? Backdrop
    {
        get => GetValue(BackdropProperty);
        set => SetValue(BackdropProperty, value);
    }

    public override void Render(DrawingContext dc)
    {
        base.Render(dc);
        var rect = new Rect(Bounds.Size);
        if (!MapDrawing.HasArea(rect.Size)) return;
        if (rect.Width <= 1 || rect.Height <= 1 || Report is not { } report || RouteView.For(report) is not { } view) return;
        var points = report.Positions.ToList();
        double w = rect.Width, h = rect.Height;
        Point At(double lat, double lon) => new((lon - view.West) / (view.East - view.West) * w, (view.North - lat) / (view.North - view.South) * h);
        Point Of(ReportSample s) => At(s.Lat!.Value, s.Lon!.Value);

        using (dc.PushClip(new RoundedRect(rect, 6)))
        {
            IBrush accent = Accent;
            using (dc.PushOpacity(0.08)) dc.DrawRectangle(accent, null, rect);
            if (Backdrop is { } backdrop) dc.DrawImage(backdrop, rect);

            // Cities stay readable over the photograph.
            static FormattedText Name(string text) => MapDrawing.Text(text, 11, Brushes.White, CultureInfo.CurrentCulture);
            foreach (CityLabel city in Cities.Place(view, (lat, lon) => At(lat, lon), name => { FormattedText f = Name(name); return new Size(f.Width + 8, f.Height); }, w, h, max: 8))
            {
                FormattedText text = Name(city.Name);
                dc.DrawEllipse(Brushes.White, new Pen(CityTag, 1), new Point(city.X, city.Y), 2.5, 2.5);
                dc.DrawRectangle(CityTag, null, new Rect(city.X + 5, city.Y - text.Height / 2 - 1, text.Width + 8, text.Height + 2), 3, 3);
                dc.DrawText(text, new Point(city.X + 9, city.Y - text.Height / 2));
            }

            // The route: white under the accent colour, so it shows on any picture.
            var route = new StreamGeometry();
            using (StreamGeometryContext g = route.Open())
            {
                ReportSample? last = null;
                foreach (ReportSample s in points)
                {
                    // A jump (a move to another place) starts a new line.
                    if (last is null || Scenery.Geo.DistanceM(last.Lat!.Value, last.Lon!.Value, s.Lat!.Value, s.Lon!.Value) > 50_000)
                    {
                        if (last is not null) g.EndFigure(isClosed: false);
                        g.BeginFigure(Of(s), false);
                    }
                    else g.LineTo(Of(s));
                    last = s;
                }
                g.EndFigure(isClosed: false);
            }
            dc.DrawGeometry(null, new Pen(Brushes.White, 5) { LineJoin = PenLineJoin.Round, LineCap = PenLineCap.Round }, route);
            dc.DrawGeometry(null, new Pen(accent, 3) { LineJoin = PenLineJoin.Round, LineCap = PenLineCap.Round }, route);

            IReadOnlyList<ReportSample> all = report.Samples;
            ReportSample? where = null;
            var outline = new Pen(Brushes.White, 1.5);
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].Lat is not null && all[i].Lon is not null) where = all[i];
                long more = i == 0 ? 0 : all[i].StandIns - all[i - 1].StandIns;
                if (more > 0 && where is not null)
                {
                    double r = 3 + Math.Min(5, Math.Log2(more));
                    Point center = Of(where);
                    using (dc.PushOpacity(0.85)) dc.DrawEllipse(StandIns, null, center, r, r);
                    dc.DrawEllipse(null, outline, center, r, r);
                }
            }
            dc.DrawEllipse(Builds, outline, Of(points[0]), 5, 5);
            dc.DrawEllipse(ThemeBrush("TextFillColorPrimaryBrush", Colors.Black), outline, Of(points[^1]), 5, 5);
        }
        dc.DrawRectangle(null, new Pen(Grid, 1), rect.Deflate(0.5), 6, 6);
    }
}
