using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OrthoStreamXP.Gui;

internal sealed partial class HybridMapView
{
    private HybridMapViewModel? _bound;
    private bool _userInteracted;

    public HybridMapView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        PreviewKeyDown += OnPreviewKeyDown;
        MapView.HoverChanged += (_, tile) => _bound?.SetHover(tile);
        MapView.TilesEdited += (_, args) => _bound?.HandleMapEdit(args);
        MapView.PreviewMouseWheel += (_, _) => _userInteracted = true;
        MapView.PreviewMouseLeftButtonDown += (_, _) => _userInteracted = true;
        MapView.PreviewMouseRightButtonDown += (_, _) => _userInteracted = true;
        MapView.Loaded += (_, _) => ApplyDefaultViewIfReady();
        MapView.SizeChanged += (_, _) => ApplyDefaultViewIfReady();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox) return;
        if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control && _bound?.UndoCommand.CanExecute(null) == true)
        {
            _bound.UndoCommand.Execute(null);
            e.Handled = true;
        }
        else if (((e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.Control)
                  || (e.Key == Key.Z && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)))
                 && _bound?.RedoCommand.CanExecute(null) == true)
        {
            _bound.RedoCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_bound is not null) _bound.FrameRequested -= OnFrameRequested;
        _bound = e.NewValue as HybridMapViewModel;
        if (_bound is not null) _bound.FrameRequested += OnFrameRequested;
    }

    private void OnFrameRequested(object? sender, MapFrame frame)
    {
        _userInteracted = true;
        MapView.Frame(frame.West, frame.South, frame.East, frame.North, maxPixelsPerDegree: 18);
    }

    private void ApplyDefaultViewIfReady()
    {
        if (_userInteracted || MapView.ActualWidth <= 0 || MapView.ActualHeight <= 0) return;
        ResetWorldView();
    }

    private void ResetWorldView()
    {
        double scale = Math.Max(MapView.ActualWidth * 1.08, MapView.ActualHeight * 1.15);
        double ppd = scale > 0 ? scale / 360.0 : 2.8;
        MapView.CenterOn(18, 8, ppd);
    }

    private void OnZoomIn(object sender, RoutedEventArgs e)
    {
        _userInteracted = true;
        MapView.ZoomBy(1.5);
    }

    private void OnZoomOut(object sender, RoutedEventArgs e)
    {
        _userInteracted = true;
        MapView.ZoomBy(1 / 1.5);
    }

    private void OnResetView(object sender, RoutedEventArgs e)
    {
        _userInteracted = false;
        ResetWorldView();
    }

    private void OnRegionBoxFocused(object sender, RoutedEventArgs e)
    {
        if (RegionBox.Text.Length > 0 && _bound?.Regions.Matches.Count > 0) RegionPopup.IsOpen = true;
    }

    private void OnRegionBoxLostFocus(object sender, RoutedEventArgs e) => RegionPopup.IsOpen = false;

    private void OnRegionBoxClicked(object sender, MouseButtonEventArgs e)
    {
        if (RegionBox.Text.Length > 0 && _bound?.Regions.Matches.Count > 0) RegionPopup.IsOpen = true;
    }

    private void OnRegionTextChanged(object sender, TextChangedEventArgs e) =>
        RegionPopup.IsOpen = RegionBox.IsKeyboardFocusWithin && RegionBox.Text.Length > 0 && _bound?.Regions.Matches.Count > 0;

    private void OnRegionBoxKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            RegionPopup.IsOpen = false;
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter && _bound?.AddRegionToLayerCommand.CanExecute(null) == true)
        {
            _bound.AddRegionToLayerCommand.Execute(null);
            RegionPopup.IsOpen = false;
            e.Handled = true;
        }
    }

    private void OnRegionClicked(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(RegionList, e.OriginalSource as DependencyObject) is ListBoxItem item && _bound is not null)
        {
            RegionList.SelectedItem = item.DataContext;
            RegionPopup.IsOpen = false;
        }
    }
}