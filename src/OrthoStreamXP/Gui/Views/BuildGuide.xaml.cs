using System.Windows;

namespace OrthoStreamXP.Gui;

/// <summary>
/// How to use the Build tab and what its options are for. It stays open beside the page, to be read while following it; its data
/// context is the page's model, by which the setup's builder shows nothing of the world objects.
/// </summary>
internal sealed partial class BuildGuide
{
    public BuildGuide() => InitializeComponent();

    /// <summary>Opens the guide over <paramref name="owner"/>, or brings up the one open there.</summary>
    public static void ShowFor(Window owner, object? model)
    {
        BuildGuide guide = owner.OwnedWindows.OfType<BuildGuide>().FirstOrDefault() ?? new BuildGuide { Owner = owner };
        guide.DataContext = model;
        if (guide.WindowState == WindowState.Minimized) guide.WindowState = WindowState.Normal;
        guide.Show();
        guide.Activate();
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
