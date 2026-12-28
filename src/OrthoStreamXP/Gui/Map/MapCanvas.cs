using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace OrthoStreamXP.Gui;

/// <summary>Places map pictures at scaled sizes and places labels at their fixed desired sizes.</summary>
internal sealed class MapCanvas : Panel
{
    public static readonly AttachedProperty<double> XProperty = AvaloniaProperty.RegisterAttached<MapCanvas, Control, double>("X");
    public static readonly AttachedProperty<double> YProperty = AvaloniaProperty.RegisterAttached<MapCanvas, Control, double>("Y");
    public static readonly AttachedProperty<double> SpanWidthProperty =
        AvaloniaProperty.RegisterAttached<MapCanvas, Control, double>("SpanWidth", double.NaN);
    public static readonly AttachedProperty<double> SpanHeightProperty =
        AvaloniaProperty.RegisterAttached<MapCanvas, Control, double>("SpanHeight", double.NaN);

    private ZoomPanel? _host;
    private double _scale = 1;

    static MapCanvas()
    {
        AffectsParentArrange<MapCanvas>(XProperty, YProperty);
        AffectsParentMeasure<MapCanvas>(SpanWidthProperty, SpanHeightProperty);
    }

    public static double GetX(Control element) => element.GetValue(XProperty);
    public static void SetX(Control element, double value) => element.SetValue(XProperty, value);
    public static double GetY(Control element) => element.GetValue(YProperty);
    public static void SetY(Control element, double value) => element.SetValue(YProperty, value);
    public static double GetSpanWidth(Control element) => element.GetValue(SpanWidthProperty);
    public static void SetSpanWidth(Control element, double value) => element.SetValue(SpanWidthProperty, value);
    public static double GetSpanHeight(Control element) => element.GetValue(SpanHeightProperty);
    public static void SetSpanHeight(Control element, double value) => element.SetValue(SpanHeightProperty, value);

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (Control child in Children)
            child.Measure(Span(child) ?? new Size(double.PositiveInfinity, double.PositiveInfinity));
        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (Control child in Children)
        {
            var at = new Point(GetX(child), GetY(child));
            Point screen = _host?.Viewport.ToScreen(at) ?? at;
            child.Arrange(new Rect(screen, Span(child) ?? child.DesiredSize));
        }
        return finalSize;
    }

    private Size? Span(Control child)
    {
        var size = new Size(GetSpanWidth(child) * _scale, GetSpanHeight(child) * _scale);
        return double.IsFinite(size.Width) && size.Width >= 0 && double.IsFinite(size.Height) && size.Height >= 0 ? size : null;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _host = this.FindAncestorOfType<ZoomPanel>();
        if (_host is not null) _host.ViewChanged += OnViewChanged;
        _scale = _host?.Viewport.Scale ?? 1;
        InvalidateMeasure();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_host is not null) _host.ViewChanged -= OnViewChanged;
        _host = null;
        _scale = 1;
        InvalidateMeasure();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnViewChanged(object? sender, EventArgs e)
    {
        double scale = _host?.Viewport.Scale ?? 1;
        if (_scale == scale)
        {
            InvalidateArrange();
            return;
        }
        _scale = scale;
        InvalidateMeasure();
    }
}
