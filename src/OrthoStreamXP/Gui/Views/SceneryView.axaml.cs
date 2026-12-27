using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace OrthoStreamXP.Gui;

internal sealed partial class SceneryView : UserControl
{
    private static readonly TimeSpan SearchDelay = TimeSpan.FromMilliseconds(250);
    private TopLevel? _root;
    private SceneryViewModel? _model;
    private SceneryReorder? _reorder;
    private Visual[] _visibilityPath = [];
    private IDisposable? _searchEdit;
    private int _centerRequest;

    public SceneryView()
    {
        InitializeComponent();
        SearchBox.TextChanging += OnSearchChanging;
        List.AddHandler(PointerPressedEvent, OnListPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _root = TopLevel.GetTopLevel(this);
        _root?.AddHandler(KeyDownEvent, OnEscape, RoutingStrategies.Tunnel);
        _visibilityPath = [.. this.GetSelfAndVisualAncestors()];
        foreach (Visual visual in _visibilityPath) visual.PropertyChanged += OnVisibilityChanged;
        BindModel(DataContext as SceneryViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        BindModel(null);
        foreach (Visual visual in _visibilityPath) visual.PropertyChanged -= OnVisibilityChanged;
        _visibilityPath = [];
        _root?.RemoveHandler(KeyDownEvent, OnEscape);
        _root = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_root is not null) BindModel(DataContext as SceneryViewModel);
    }

    private void BindModel(SceneryViewModel? model)
    {
        if (ReferenceEquals(_model, model)) return;
        _reorder?.Dispose();
        _reorder = null;
        CancelSearchEdit();
        _centerRequest++;
        _model = model;
        if (model is null) return;
        BindingOperations.GetBindingExpressionBase(SearchBox, TextBox.TextProperty)?.UpdateTarget();
        ConnectReorder();
    }

    private void ConnectReorder()
    {
        if (_root is not null && _visibilityPath.All(visual => visual.IsVisible) && _model is { } model)
            _reorder ??= new SceneryReorder(this, Scroller, List, model);
        else
        {
            _reorder?.Dispose();
            _reorder = null;
        }
    }

    private void OnVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty) ConnectReorder();
    }

    private void OnSearchChanging(object? sender, TextChangingEventArgs e)
    {
        CancelSearchEdit();
        if (_model is not { } model || !ReferenceEquals(model, DataContext) || SearchBox.Text == model.Search) return;
        _reorder?.Cancel();
        _searchEdit = DispatcherTimer.RunOnce(() =>
        {
            _searchEdit = null;
            if (ReferenceEquals(model, _model) && ReferenceEquals(model, DataContext))
                BindingOperations.GetBindingExpressionBase(SearchBox, TextBox.TextProperty)?.UpdateSource();
        }, SearchDelay);
    }

    private void OnListPressed(object? sender, PointerPressedEventArgs e)
    {
        // SceneryReorder arms on the page's tunnel. Clear that press while the editor's query is still pending.
        if (_searchEdit is not null || !e.Pointer.IsPrimary) _reorder?.Cancel();
    }

    private void CancelSearchEdit()
    {
        _searchEdit?.Dispose();
        _searchEdit = null;
    }

    private void ClearSearchEditor()
    {
        SearchBox.SetCurrentValue(TextBox.TextProperty, "");
        CancelSearchEdit();
    }

    private void OnEscape(object? sender, KeyEventArgs e)
    {
        // The shared reorder controller handles Escape while a row is being dragged.
        if (e.Key != Key.Escape || _reorder?.IsDragging == true || !IsEffectivelyVisible || !SearchBox.IsKeyboardFocusWithin
            || _model is not { } model || string.IsNullOrEmpty(SearchBox.Text) && model.Search.Length == 0) return;
        model.Search = "";
        ClearSearchEditor();
        e.Handled = true;
    }

    private void OnShowInList(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: SceneryPackRow row } || _model is not { } model || !model.Rows.Contains(row)) return;
        model.ShowInList(row);
        ClearSearchEditor();
        int request = ++_centerRequest;
        Dispatcher.UIThread.Post(() =>
        {
            if (request != _centerRequest || !ReferenceEquals(model, _model) || !IsEffectivelyVisible
                || !row.IsHighlighted || model.IsSearching) return;
            UpdateLayout();
            if (List.ContainerFromItem(row) is not { } container ||
                List.GetVisualAncestors().OfType<ScrollContentPresenter>()
                    .FirstOrDefault(presenter => presenter.TemplatedParent == Scroller) is not { } viewport ||
                container.TranslatePoint(default, viewport) is not { } top) return;
            double offset = Scroller.Offset.Y + top.Y - (Scroller.Viewport.Height - container.Bounds.Height) / 2;
            Scroller.Offset = new Vector(Scroller.Offset.X, Math.Clamp(offset, 0, Math.Max(0, Scroller.Extent.Height - Scroller.Viewport.Height)));
        }, DispatcherPriority.Loaded);
    }
}
