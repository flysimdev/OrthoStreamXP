using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OrthoGlobalXP.Geo;

namespace OrthoStreamXP.Gui;

/// <summary>The reusable scenery builder. Its host owns the model and the outer page scroller.</summary>
internal sealed partial class BuildSceneryView : UserControl
{
    private const double ZoomStep = 1.6, PickedMaxPixelsPerDegree = 400;
    private static readonly TimeSpan SearchDelay = TimeSpan.FromMilliseconds(200);

    private readonly Action<string> _openLink;
    private BuildSceneryViewModel? _model;
    private TopLevel? _root;
    private ScrollViewer? _pageScroller;
    private Visual[] _visibilityPath = [];
    private IDisposable? _searchEdit;
    private int _attachmentGeneration, _searchInteraction;
    private bool _mayOpenRegions, _choosingRegion, _updatingRegionText, _frameOnLayout, _followLog, _logFollowPending;

    public BuildSceneryView() : this(Shell.Open) { }

    internal BuildSceneryView(Action<string> openLink)
    {
        _openLink = openLink;
        InitializeComponent();
        RegionBox.GotFocus += OnRegionBoxFocused;
        RegionBox.LostFocus += OnRegionBoxLostFocus;
        RegionBox.TextChanging += OnRegionTextChanging;
        RegionBox.AddHandler(PointerPressedEvent, OnRegionBoxPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        RegionBox.AddHandler(KeyDownEvent, OnRegionBoxKey, RoutingStrategies.Tunnel);
        RegionList.AddHandler(PointerReleasedEvent, OnRegionReleased, RoutingStrategies.Tunnel);
        LogLines.AddHandler(Control.RequestBringIntoViewEvent,
            static (_, e) => e.Handled = true,
            RoutingStrategies.Bubble, handledEventsToo: true);
        LogLines.AddHandler(ScrollViewer.ScrollChangedEvent, OnLogScrolled, RoutingStrategies.Bubble, handledEventsToo: true);
        LogLines.EffectiveViewportChanged += OnLogViewportChanged;
        LayoutUpdated += OnLayoutUpdated;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _root = TopLevel.GetTopLevel(this);
        _root?.AddHandler(PointerPressedEvent, OnOutsidePressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        if (_root is Window window) window.Deactivated += OnWindowDeactivated;

        _visibilityPath = [.. this.GetSelfAndVisualAncestors()];
        foreach (Visual visual in _visibilityPath) visual.PropertyChanged += OnVisibilityChanged;
        _pageScroller = this.FindAncestorOfType<ScrollViewer>();
        if (_pageScroller is { } scroller) scroller.ScrollChanged += OnPageScrolled;

        SetModel(DataContext as BuildSceneryViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        SetModel(null);
        if (_pageScroller is { } scroller) scroller.ScrollChanged -= OnPageScrolled;
        _pageScroller = null;
        foreach (Visual visual in _visibilityPath) visual.PropertyChanged -= OnVisibilityChanged;
        _visibilityPath = [];
        if (_root is Window window) window.Deactivated -= OnWindowDeactivated;
        _root?.RemoveHandler(PointerPressedEvent, OnOutsidePressed);
        _root = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_root is not null) SetModel(DataContext as BuildSceneryViewModel);
    }

    private void SetModel(BuildSceneryViewModel? model)
    {
        if (ReferenceEquals(_model, model)) return;

        _attachmentGeneration++;
        DismissRegions();
        CancelSearchEdit();
        _frameOnLayout = _followLog = _logFollowPending = false;
        if (_model is { } previous)
        {
            MapView.HoverChanged -= OnHoverChanged;
            previous.FrameRequested -= OnFrameRequested;
            previous.BuildLog.CollectionChanged -= OnLogChanged;
            previous.Regions.PropertyChanged -= OnRegionsChanged;
            previous.SetHover(null);
        }

        _model = model;
        RegionPopupBody.DataContext = model;
        ShowRegionText(model?.Regions.Text);
        if (model is null) return;
        MapView.HoverChanged += OnHoverChanged;
        model.FrameRequested += OnFrameRequested;
        model.BuildLog.CollectionChanged += OnLogChanged;
        model.Regions.PropertyChanged += OnRegionsChanged;
        _frameOnLayout = true;
        MapView.InvalidateArrange();
        if (model.BuildLog.Count > 0) FollowLog();
    }

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (!_frameOnLayout || !MapView.IsEffectivelyVisible || MapView.Bounds.Width <= 0 || MapView.Bounds.Height <= 0) return;
        _frameOnLayout = false;
        if (!ShowPicked()) MapView.CenterOn(50, 12, 10);
    }

    private void OnVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty) return;
        if (sender is Visual { IsVisible: false }) DismissRegions();
        else ScheduleLogFollow();
    }

    private void OnHoverChanged(object? sender, TileCoordinate? tile) => _model?.SetHover(tile);

    private void OnFrameRequested(object? sender, MapFrame frame)
    {
        _frameOnLayout = false;
        MapView.Frame(frame.West, frame.South, frame.East, frame.North);
    }

    private void OnZoomIn(object? sender, RoutedEventArgs e) => MapView.ZoomBy(ZoomStep);

    private void OnZoomOut(object? sender, RoutedEventArgs e) => MapView.ZoomBy(1 / ZoomStep);

    private void OnShowPicked(object? sender, RoutedEventArgs e) => ShowPicked();

    private bool ShowPicked()
    {
        if (_model?.Map.Selected is not { Count: > 0 } picked) return false;
        MapView.Frame(picked.Min(t => t.Lon), picked.Min(t => t.Lat), picked.Max(t => t.Lon) + 1, picked.Max(t => t.Lat) + 1, PickedMaxPixelsPerDegree);
        return true;
    }

    private void OnRegionBoxFocused(object? sender, GotFocusEventArgs e) => StartRegionInteraction();

    private void OnRegionBoxPressed(object? sender, PointerPressedEventArgs e) => StartRegionInteraction();

    private void OnRegionBoxLostFocus(object? sender, RoutedEventArgs e)
    {
        int generation = _attachmentGeneration, interaction = _searchInteraction;
        Dispatcher.UIThread.Post(() =>
        {
            var focused = _root?.FocusManager?.GetFocusedElement();
            if (generation == _attachmentGeneration && interaction == _searchInteraction &&
                !IsInside(focused, RegionBox) && !IsInside(focused, RegionPopupBody))
                DismissRegions();
        }, DispatcherPriority.Input);
    }

    private void OnRegionTextChanging(object? sender, TextChangingEventArgs e)
    {
        if (_model is not { } model || _updatingRegionText || _choosingRegion || !RegionBox.IsFocused) return;

        StartRegionInteraction();
        CancelSearchEdit();
        if (RegionBox.Text == model.Regions.Text) return;
        int generation = _attachmentGeneration;
        // TextChanging is synchronous. Posted TextChanged events may belong to a dismissed search or another model.
        _searchEdit = DispatcherTimer.RunOnce(() =>
        {
            _searchEdit = null;
            if (generation == _attachmentGeneration && ReferenceEquals(_model, model)) model.Regions.Text = RegionBox.Text ?? "";
        }, SearchDelay);
    }

    private void CancelSearchEdit()
    {
        _searchEdit?.Dispose();
        _searchEdit = null;
    }

    private void OnRegionsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_model is not { } model || !ReferenceEquals(sender, model.Regions)) return;
        if (e.PropertyName == nameof(RegionSearch.Text))
        {
            CancelSearchEdit();
            ShowRegionText(model.Regions.Text);
        }
        if (e.PropertyName == nameof(RegionSearch.Matches)) UpdateRegionPopup();
    }

    private void ShowRegionText(string? text)
    {
        _updatingRegionText = true;
        try { RegionBox.Text = text; }
        finally { _updatingRegionText = false; }
    }

    private void OnRegionBoxKey(object? sender, KeyEventArgs e)
    {
        if (_model is not { } model) return;
        switch (e.Key)
        {
            case Key.Down or Key.Up:
                if (!RegionPopup.IsOpen) StartRegionInteraction();
                else MoveRegionSelection(e.Key == Key.Down ? 1 : -1);
                break;
            case Key.Enter when RegionPopup.IsOpen && RegionList.SelectedItem is RegionItem item:
                ChooseRegion(item);
                break;
            case Key.Enter when !RegionPopup.IsOpen && model.PickRegion.CanExecute(null):
                model.PickRegion.Execute(null);
                break;
            case Key.Escape when RegionPopup.IsOpen || _mayOpenRegions:
                DismissRegions();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void OnRegionReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Left && e.Source is Visual source &&
            source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { DataContext: RegionItem item } container &&
            ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(container), RegionList))
        {
            ChooseRegion(item);
            e.Handled = true;
        }
    }

    private void OnOutsidePressed(object? sender, PointerPressedEventArgs e)
    {
        if (!IsInside(e.Source, RegionBox) && !IsInside(e.Source, RegionPopupBody) &&
            !(RegionPopup.Host is Visual popupRoot && IsInside(e.Source, popupRoot)))
            DismissRegions();
    }

    private static bool IsInside(object? source, Visual container) =>
        source is Visual visual && (visual == container || container.IsVisualAncestorOf(visual));

    private void OnPageScrolled(object? sender, ScrollChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, _pageScroller) && e.OffsetDelta.Y != 0) DismissRegions();
    }

    private void OnWindowDeactivated(object? sender, EventArgs e) => DismissRegions();

    private void StartRegionInteraction()
    {
        if (_choosingRegion) return;
        _searchInteraction++;
        _mayOpenRegions = true;
        UpdateRegionPopup();
    }

    private void UpdateRegionPopup()
    {
        bool open = _mayOpenRegions && !_choosingRegion && RegionBox.IsFocused && IsEffectivelyVisible &&
            _model?.Regions.Matches.Count > 0;
        if (open == RegionPopup.IsOpen) return;
        RegionPopup.IsOpen = open;
        RegionPopupBody.Opacity = open ? 1 : 0;
    }

    private void DismissRegions()
    {
        _searchInteraction++;
        _mayOpenRegions = false;
        UpdateRegionPopup();
    }

    private void MoveRegionSelection(int step)
    {
        if (RegionList.ItemCount == 0) return;
        RegionList.SelectedIndex = Math.Clamp(RegionList.SelectedIndex + step, 0, RegionList.ItemCount - 1);
        RegionList.ScrollIntoView(RegionList.SelectedIndex);
    }

    private void ChooseRegion(RegionItem item)
    {
        if (_model is not { } model) return;
        CancelSearchEdit();
        DismissRegions();
        _choosingRegion = true;
        try
        {
            model.Regions.Choose(item);
            RegionBox.Focus();
            RegionBox.CaretIndex = RegionBox.Text?.Length ?? 0;
        }
        finally
        {
            _choosingRegion = false;
        }
    }

    private void OnAttributionClicked(object? sender, RoutedEventArgs e) => _openLink("https://www.openstreetmap.org/copyright");

    private void OnLogChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add) FollowLog();
    }

    private void FollowLog()
    {
        _followLog = true;
        ScheduleLogFollow();
    }

    private void OnLogScrolled(object? sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentDelta.Y != 0) ScheduleLogFollow();
    }

    private void OnLogViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        // Avalonia virtualizes against the intersection of the inner and outer viewports.
        // When the page reveals the log, retry a follow that could only set its offset while clipped.
        if (new Rect(LogLines.Bounds.Size).Intersects(e.EffectiveViewport)) ScheduleLogFollow();
    }

    private void ScheduleLogFollow()
    {
        if (!_followLog || _logFollowPending || _model is not { } model) return;
        _logFollowPending = true;
        int generation = _attachmentGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            if (generation != _attachmentGeneration || !ReferenceEquals(_model, model)) return;
            try
            {
                if (!IsEffectivelyVisible || !ReferenceEquals(LogLines.ItemsSource, model.BuildLog) || LogLines.ItemCount == 0)
                    return;
                int last = LogLines.ItemCount - 1;
                LogLines.ScrollIntoView(last);
                if (LogLines.ContainerFromIndex(last) is { } row &&
                    row.FindAncestorOfType<ScrollContentPresenter>() is { } viewport &&
                    row.TranslatePoint(default, viewport) is { } point)
                    _followLog = point.Y < -0.5 || point.Y + row.Bounds.Height > viewport.Bounds.Height + 0.5;
            }
            finally
            {
                if (generation == _attachmentGeneration) _logFollowPending = false;
            }
        }, DispatcherPriority.Background);
    }
}
