using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace OrthoStreamXP.Gui;

/// <summary>Tracks a captured scenery row and passes the original layout gap to the page model.</summary>
internal sealed class SceneryReorder : IDisposable
{
    private const double EdgeSize = 48;
    private readonly Control _page;
    private readonly ScrollViewer _scroller;
    private readonly ItemsControl _list;
    private readonly SceneryViewModel _model;
    private readonly DispatcherTimer _edgeTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private TopLevel? _root;
    private ArmedRow? _armed;
    private ReorderPreview? _preview, _returning;
    private DragGhost? _ghost;
    private ScrollContentPresenter? _viewport;
    private Point _lastPoint;
    private double _rowLeft;
    private bool _disposed;

    public SceneryReorder(Control page, ScrollViewer scroller, ItemsControl list, SceneryViewModel model)
    {
        _page = page;
        _scroller = scroller;
        _list = list;
        _model = model;
        page.AddHandler(InputElement.PointerPressedEvent, OnPress, RoutingStrategies.Tunnel, handledEventsToo: true);
        page.AddHandler(InputElement.PointerMovedEvent, OnMove, RoutingStrategies.Tunnel, handledEventsToo: true);
        page.AddHandler(InputElement.PointerReleasedEvent, OnRelease, RoutingStrategies.Tunnel, handledEventsToo: true);
        page.PointerCaptureLost += OnCaptureLost;
        page.DataContextChanged += OnContextChanged;
        page.AttachedToVisualTree += OnAttached;
        page.DetachedFromVisualTree += OnDetached;
        _edgeTimer.Tick += OnEdgeTick;
        Connect();
    }

    public bool IsDragging => _preview is not null;

    public void Cancel() => End(animate: _preview?.IsValid(_list) == true);

    private void Connect()
    {
        if (_root is not null || TopLevel.GetTopLevel(_page) is not { } root) return;
        _root = root;
        root.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        root.ScalingChanged += OnScalingChanged;
        if (root is Window window) window.Deactivated += OnDeactivated;
        _model.PropertyChanged += OnModelChanged;
        _model.Rows.CollectionChanged += OnCollectionChanged;
        ((INotifyCollectionChanged)_model.Shown).CollectionChanged += OnCollectionChanged;
    }

    private void Disconnect()
    {
        if (_root is not { } root) return;
        _root = null;
        root.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
        root.ScalingChanged -= OnScalingChanged;
        if (root is Window window) window.Deactivated -= OnDeactivated;
        _model.PropertyChanged -= OnModelChanged;
        _model.Rows.CollectionChanged -= OnCollectionChanged;
        ((INotifyCollectionChanged)_model.Shown).CollectionChanged -= OnCollectionChanged;
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e) => Connect();

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        EndImmediately();
        Disconnect();
    }

    private void OnContextChanged(object? sender, EventArgs e) => EndImmediately();

    private void OnScalingChanged(object? sender, EventArgs e) => EndImmediately();

    private void OnDeactivated(object? sender, EventArgs e) => Cancel();

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SceneryViewModel.Search) or nameof(SceneryViewModel.CanDrag) or nameof(SceneryViewModel.CanEdit))
            if (!_model.CanDrag || e.PropertyName == nameof(SceneryViewModel.Search)) Cancel();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => EndImmediately();

    private void OnPress(object? sender, PointerPressedEventArgs e)
    {
        if (_armed is not null || _root is null || !_model.CanDrag || !_page.IsEffectivelyEnabled) return;
        PointerPoint point = e.GetCurrentPoint(_page);
        if (point.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
            !MapInput.HoldsOnly(point.Properties, MouseButton.Left)) return;

        for (Visual? node = e.Source as Visual; node is not null && node != _list; node = node.GetVisualParent())
        {
            if (node == _page || node is Button or TextBox or SelectingItemsControl or RangeBase or ToggleSwitch) return;
            if (node is not Control candidate) continue;
            int index = _list.IndexFromContainer(candidate);
            if (index < 0)
            {
                if (candidate.Focusable) return;
                continue;
            }

            if (!OrderMatches() || index >= _model.Rows.Count || _page.TranslatePoint(point.Position, candidate) is not { } grab) return;
            _armed = new ArmedRow(e.Pointer, _model.Rows[index], candidate, index, point.Position, grab.Y);
            return;
        }
    }

    private void OnMove(object? sender, PointerEventArgs e)
    {
        if (_armed is not { } armed || e.Pointer != armed.Pointer) return;
        PointerPoint point = e.GetCurrentPoint(_page);
        if (!MapInput.HoldsOnly(point.Properties, MouseButton.Left))
        {
            e.Handled |= IsDragging;
            Cancel();
            return;
        }
        _lastPoint = point.Position;
        if (!IsDragging)
        {
            if (!MapInput.PastTap(_page, armed.Pointer, point.Position - armed.Start)) return;
            if (!Begin(armed)) return;
        }
        if (!UpdateDrag()) return;
        e.Handled = true;
    }

    private bool Begin(ArmedRow armed)
    {
        SettleReturning();
        if (!SourceMatches(armed) || !OrderMatches() ||
            armed.Container.TranslatePoint(default, _page) is not { } origin ||
            _list.GetVisualAncestors().OfType<ScrollContentPresenter>()
                .FirstOrDefault(presenter => ReferenceEquals(presenter.TemplatedParent, _scroller)) is not { } viewport)
        {
            End(animate: false);
            return false;
        }

        try
        {
            armed.Pointer.Capture(_page);
            if (armed.Pointer.Captured != _page || _armed != armed || DragGhost.TryCreate(_page, armed.Container) is not { } ghost)
            {
                End(animate: false);
                return false;
            }

            _ghost = ghost;
            _preview = new ReorderPreview(_list, armed.Index);
            _viewport = viewport;
            _rowLeft = origin.X;
            _scroller.ScrollChanged += OnScrollChanged;
            _page.LayoutUpdated += OnLayoutUpdated;
            _edgeTimer.Start();
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException)
        {
            End(animate: false);
            Log.Info($"Could not start scenery row reorder: {ex.Message}");
            return false;
        }
        catch
        {
            End(animate: false);
            throw;
        }
    }

    private bool SourceMatches(ArmedRow row) =>
        _model.CanDrag && _page.IsEffectivelyEnabled && row.Index < _model.Rows.Count && row.Index < _model.Shown.Count &&
        ReferenceEquals(row.Row, _model.Rows[row.Index]) && ReferenceEquals(row.Row, _model.Shown[row.Index]) &&
        ReferenceEquals(row.Container, _list.ContainerFromIndex(row.Index)) &&
        ReferenceEquals(row.Row, _list.ItemFromContainer(row.Container));

    private bool OrderMatches()
    {
        if (_model.Rows.Count != _model.Shown.Count || _model.Rows.Count != _list.Items.Count) return false;
        for (int i = 0; i < _model.Rows.Count; i++)
            if (!ReferenceEquals(_model.Rows[i], _model.Shown[i]) || !ReferenceEquals(_model.Rows[i], _list.Items[i])) return false;
        return true;
    }

    private bool UpdateDrag()
    {
        if (_preview is not { } preview || _armed is not { } armed) return false;
        if (armed.Pointer.Captured != _page)
        {
            Cancel();
            return false;
        }
        if (!SourceMatches(armed) || !preview.IsValid(_list) || _viewport?.IsEffectivelyVisible != true)
        {
            End(animate: false);
            return false;
        }

        _ghost?.MoveTo(new Point(_rowLeft, _lastPoint.Y - armed.GrabY));
        preview.Show(Gap(preview, _lastPoint));
        return true;
    }

    private int? Gap(ReorderPreview preview, Point point)
    {
        if (PointInViewport(point) is null ||
            _page.TranslatePoint(point, _list) is not { } listPoint || !new Rect(_list.Bounds.Size).Contains(listPoint)) return null;
        for (Visual? ancestor = _list; ancestor is not null && ancestor != _page; ancestor = ancestor.GetVisualParent())
        {
            if (!ancestor.ClipToBounds && ancestor.Clip is null) continue;
            if (_page.TranslatePoint(point, ancestor) is not { } local ||
                (ancestor.ClipToBounds && !new Rect(ancestor.Bounds.Size).Contains(local)) ||
                (ancestor.Clip is { } clip && !clip.FillContains(local))) return null;
        }
        return _page.TranslatePoint(point, preview.Panel) is { } panelPoint ? preview.InsertIndex(panelPoint) : null;
    }

    private Point? PointInViewport(Point point)
    {
        if (_viewport is not { } viewport || _page.TranslatePoint(point, viewport) is not { } local ||
            !new Rect(viewport.Bounds.Size).Contains(local)) return null;

        if (_page.TranslatePoint(point, _scroller) is { } scrollerPoint &&
            _scroller.InputHitTest(scrollerPoint) is Visual hit &&
            hit.GetSelfAndVisualAncestors().Any(element => element is ScrollBar)) return null;
        return local;
    }

    private int ScrollDirection()
    {
        if (_viewport is not { } viewport || PointInViewport(_lastPoint) is not { } point) return 0;
        double height = viewport.Bounds.Height;
        double edge = Math.Min(EdgeSize, height / 2);
        if (point.Y < edge && _scroller.Offset.Y > 0) return -1;
        return point.Y >= height - edge && _scroller.Offset.Y < _scroller.Extent.Height - _scroller.Viewport.Height ? 1 : 0;
    }

    private void OnEdgeTick(object? sender, EventArgs e)
    {
        // Avalonia does not raise capture-lost on an ancestor when capture moves to its descendant.
        if (_armed?.Pointer.Captured != _page)
        {
            Cancel();
            return;
        }
        int direction = ScrollDirection();
        if (direction < 0) _scroller.LineUp();
        else if (direction > 0) _scroller.LineDown();
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, _scroller)) UpdateDrag();
    }

    private void OnLayoutUpdated(object? sender, EventArgs e) => UpdateDrag();

    private void OnRelease(object? sender, PointerReleasedEventArgs e)
    {
        if (_armed is not { } armed || e.Pointer != armed.Pointer || e.InitialPressMouseButton != MouseButton.Left) return;
        if (_preview is not { } preview)
        {
            End(animate: false);
            return;
        }

        PointerPoint point = e.GetCurrentPoint(_page);
        int? gap = e.Pointer.Captured == _page && MapInput.HoldsOnly(point.Properties, MouseButton.None) && SourceMatches(armed) &&
            OrderMatches() && preview.IsValid(_list) ? Gap(preview, point.Position) : null;
        e.Handled = true;
        if (gap is { } at && at >= 0 && at <= _model.Rows.Count)
        {
            End(animate: false);
            _model.Drop(armed.Row, at);
        }
        else Cancel();
    }

    private void OnCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_armed?.Pointer == e.Pointer && (e.Source == _page || e.Pointer.Captured is null)) Cancel();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !_page.IsEffectivelyVisible) return;
        if (_armed is not null) Cancel();
        else if (_model.IsSearching) _model.Search = "";
        else return;
        e.Handled = true;
    }

    private void EndImmediately()
    {
        End(animate: false);
        SettleReturning();
    }

    private void SettleReturning()
    {
        _returning?.Reset(animate: false);
        _returning = null;
    }

    private void End(bool animate)
    {
        ArmedRow? armed = _armed;
        ReorderPreview? preview = _preview;
        DragGhost? ghost = _ghost;
        _armed = null;
        _preview = null;
        _ghost = null;
        _viewport = null;
        _edgeTimer.Stop();
        _scroller.ScrollChanged -= OnScrollChanged;
        _page.LayoutUpdated -= OnLayoutUpdated;
        try
        {
            if (animate) _returning = preview;
            preview?.Reset(animate);
        }
        finally
        {
            try { ghost?.Dispose(); }
            finally
            {
                if (armed is not null && armed.Pointer.Captured == _page) armed.Pointer.Capture(null);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            EndImmediately();
        }
        finally
        {
            Disconnect();
            _page.RemoveHandler(InputElement.PointerPressedEvent, OnPress);
            _page.RemoveHandler(InputElement.PointerMovedEvent, OnMove);
            _page.RemoveHandler(InputElement.PointerReleasedEvent, OnRelease);
            _page.PointerCaptureLost -= OnCaptureLost;
            _page.DataContextChanged -= OnContextChanged;
            _page.AttachedToVisualTree -= OnAttached;
            _page.DetachedFromVisualTree -= OnDetached;
            _edgeTimer.Tick -= OnEdgeTick;
        }
    }

    private sealed record ArmedRow(IPointer Pointer, SceneryPackRow Row, Control Container, int Index, Point Start, double GrabY);
}
