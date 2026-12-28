using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace OrthoStreamXP.Gui;

/// <summary>Latitude and longitude lines whose degree intervals grow as the Cache map zooms out.</summary>
internal sealed class Graticule : Control
{
    public static readonly StyledProperty<MapProjection?> ProjectionProperty = AvaloniaProperty.Register<Graticule, MapProjection?>(nameof(Projection));
    public static readonly StyledProperty<IBrush> StrokeProperty = AvaloniaProperty.Register<Graticule, IBrush>(nameof(Stroke), Brushes.Gray);
    public static readonly StyledProperty<IBrush> ForegroundProperty = AvaloniaProperty.Register<Graticule, IBrush>(nameof(Foreground), Brushes.Black);
    public static readonly StyledProperty<IBrush> LabelBackgroundProperty =
        AvaloniaProperty.Register<Graticule, IBrush>(nameof(LabelBackground), Brushes.White);

    private static readonly int[] Steps = [1, 2, 5, 10, 15, 30];
    private const double MinSpacing = 44, FontSize = 11;
    private ZoomPanel? _host;
    private TopLevel? _root;

    static Graticule() => AffectsRender<Graticule>(ProjectionProperty, StrokeProperty, ForegroundProperty, LabelBackgroundProperty);

    public Graticule() => IsHitTestVisible = false;

    public MapProjection? Projection { get => GetValue(ProjectionProperty); set => SetValue(ProjectionProperty, value); }
    public IBrush Stroke { get => GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public IBrush Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public IBrush LabelBackground { get => GetValue(LabelBackgroundProperty); set => SetValue(LabelBackgroundProperty, value); }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var rect = new Rect(Bounds.Size);
        if (_host is null || Projection is not { } map || !MapDrawing.HasArea(rect.Size) ||
            !double.IsFinite(map.Unit) || map.Unit <= 0 || !double.IsFinite(map.DegreeWidth) || map.DegreeWidth <= 0) return;
        MapViewport view = _host.Viewport;
        Point topLeft = view.ToMap(rect.TopLeft), bottomRight = view.ToMap(rect.BottomRight);
        double west = map.Lon(topLeft.X), east = map.Lon(bottomRight.X);
        double south = map.Lat(bottomRight.Y), north = map.Lat(topLeft.Y);
        if (!double.IsFinite(west) || !double.IsFinite(east) || !double.IsFinite(south) || !double.IsFinite(north)) return;

        double scaling = _root?.RenderScaling ?? 1;
        int lonStep = Step(map.DegreeWidth * view.Scale), latStep = Step(map.Unit * view.Scale);
        var pen = new Pen(Stroke, 1);
        var labels = new List<(string Text, double Coordinate, bool Latitude)>();
        using var clip = context.PushClip(rect);
        using (context.PushOpacity(0.45))
        {
            for (int lon = FloorTo(Math.Max(-180, west), lonStep); lon <= Math.Min(180, east); lon += lonStep)
            {
                double x = MapDrawing.LineCenter(view.ToScreen(new Point(map.X(lon), 0)).X, scaling);
                context.DrawLine(pen, new Point(x, 0), new Point(x, rect.Height));
                labels.Add((FormattableString.Invariant($"{Math.Abs(lon)}°{(lon >= 0 ? 'E' : 'W')}"), x, false));
            }
            for (int lat = FloorTo(Math.Max(-90, south), latStep); lat <= Math.Min(90, north); lat += latStep)
            {
                double y = MapDrawing.LineCenter(view.ToScreen(new Point(0, map.Y(lat))).Y, scaling);
                context.DrawLine(pen, new Point(0, y), new Point(rect.Width, y));
                labels.Add((FormattableString.Invariant($"{Math.Abs(lat)}°{(lat >= 0 ? 'N' : 'S')}"), y, true));
            }
        }

        foreach (var (text, position, latitude) in labels)
        {
            FormattedText formatted = MapDrawing.Text(text, FontSize, Foreground, CultureInfo.InvariantCulture);
            var at = latitude ? new Point(4, position - formatted.Height / 2) : new Point(position + 3, 3);
            if (latitude ? at.Y < formatted.Height + 6 || at.Y + formatted.Height > rect.Height
                : at.X < 44 || at.X + formatted.Width > rect.Width) continue;
            var box = new Rect(at.X - 3, at.Y - 1, formatted.Width + 6, formatted.Height + 2);
            using (context.PushOpacity(0.85))
                context.DrawRectangle(LabelBackground, null, box, 3, 3);
            context.DrawText(formatted, at);
        }
    }

    internal static int Step(double pixelsPerDegree)
    {
        foreach (int step in Steps)
            if (step * pixelsPerDegree >= MinSpacing) return step;
        return Steps[^1];
    }

    private static int FloorTo(double degrees, int step) => (int)Math.Floor(degrees / step) * step;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _host = this.FindAncestorOfType<ZoomPanel>();
        _root = e.Root as TopLevel;
        if (_host is not null) _host.ViewChanged += OnViewChanged;
        if (_root is not null) _root.ScalingChanged += OnViewChanged;
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_host is not null) _host.ViewChanged -= OnViewChanged;
        if (_root is not null) _root.ScalingChanged -= OnViewChanged;
        _host = null;
        _root = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnViewChanged(object? sender, EventArgs e) => InvalidateVisual();
}
