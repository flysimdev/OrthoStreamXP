using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace OrthoStreamXP.Gui;

internal sealed partial class HomeView : UserControl
{
    public HomeView() => InitializeComponent();

    private void OnPackageToggleChanged(object? sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: PackageRow row } check) return;
        // A failed write leaves the source value unchanged while the TwoWay binding is updating it.
        Dispatcher.UIThread.Post(() =>
        {
            if (check.IsAttachedToVisualTree() && ReferenceEquals(check.DataContext, row) && check.IsChecked != row.IsMounted)
                check.SetCurrentValue(ToggleButton.IsCheckedProperty, row.IsMounted);
        });
    }
}
