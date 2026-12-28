using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace OrthoStreamXP.Gui;

/// <summary>Keeps the preview at the top of the Settings viewport until its section scrolls away.</summary>
internal sealed class StickyHeader : IDisposable
{
    private readonly ScrollViewer _scroller;
    private readonly Control _header;
    private readonly Action<bool> _pinnedChanged;
    private readonly TranslateTransform _shift = new();
    private readonly ITransform? _originalTransform;
    private readonly RelativePoint _originalOrigin;
    private readonly int _originalZIndex;
    private Control? _parent;
    private bool _pinned, _disposed;
    private DispatcherOperation? _update;

    public StickyHeader(ScrollViewer scroller, Control header, Action<bool> pinnedChanged)
    {
        _scroller = scroller;
        _header = header;
        _pinnedChanged = pinnedChanged;
        _originalTransform = header.RenderTransform;
        _originalOrigin = header.RenderTransformOrigin;
        _originalZIndex = header.ZIndex;
        header.SetCurrentValue(Visual.RenderTransformProperty, _shift);
        header.SetCurrentValue(Visual.RenderTransformOriginProperty, RelativePoint.TopLeft);
        header.SetCurrentValue(Visual.ZIndexProperty, 1);

        scroller.ScrollChanged += OnScroll;
        header.AttachedToVisualTree += OnAttached;
        header.DetachedFromVisualTree += OnDetached;
        header.LayoutUpdated += OnLayout;
        header.PropertyChanged += OnGeometryProperty;
        Schedule();
    }

    private void OnScroll(object? sender, ScrollChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, _scroller)) Schedule();
    }

    private void OnLayout(object? sender, EventArgs e) => Schedule();

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e) => Schedule();

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _update?.Abort();
        _update = null;
        SetParent(null);
        SetShift(0);
    }

    private void OnGeometryProperty(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.BoundsProperty || e.Property == Visual.IsVisibleProperty) Schedule();
    }

    private void Schedule()
    {
        if (_disposed || _update is not null) return;
        _update = Dispatcher.UIThread.InvokeAsync(Update, DispatcherPriority.Background);
    }

    private void Update()
    {
        _update = null;
        if (_disposed) return;
        SetParent(_header.GetVisualParent() as Control);
        double shift = 0;
        if (_header.IsEffectivelyVisible && _parent is { } parent && _scroller.IsVisualAncestorOf(parent))
        {
            Visual viewport = _header.GetVisualAncestors().OfType<ScrollContentPresenter>()
                .FirstOrDefault(presenter => ReferenceEquals(presenter.TemplatedParent, _scroller)) as Visual ?? _scroller;
            if (_header.TranslatePoint(default, viewport) is { } headerAt && parent.TranslatePoint(default, viewport) is { } parentAt)
            {
                double top = headerAt.Y - _shift.Y;
                double bottom = parentAt.Y + parent.Bounds.Height;
                shift = Math.Clamp(-top, 0, Math.Max(0, bottom - top - _header.Bounds.Height));
            }
        }
        SetShift(shift);
    }

    private void SetParent(Control? parent)
    {
        if (parent == _parent) return;
        if (_parent is not null) _parent.PropertyChanged -= OnGeometryProperty;
        _parent = parent;
        if (_parent is not null) _parent.PropertyChanged += OnGeometryProperty;
    }

    private void SetShift(double shift)
    {
        if (_shift.Y != shift) _shift.Y = shift;
        bool pinned = shift > 0;
        if (_pinned == pinned) return;
        _pinned = pinned;
        _pinnedChanged(pinned);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _update?.Abort();
        _update = null;
        _scroller.ScrollChanged -= OnScroll;
        _header.AttachedToVisualTree -= OnAttached;
        _header.DetachedFromVisualTree -= OnDetached;
        _header.LayoutUpdated -= OnLayout;
        _header.PropertyChanged -= OnGeometryProperty;
        SetParent(null);
        _header.SetCurrentValue(Visual.RenderTransformProperty, _originalTransform);
        _header.SetCurrentValue(Visual.RenderTransformOriginProperty, _originalOrigin);
        _header.SetCurrentValue(Visual.ZIndexProperty, _originalZIndex);
        SetShift(0);
    }
}
