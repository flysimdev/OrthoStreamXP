using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OrthoStreamXP.Gui;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class AboutViewTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public Task About_refreshes_the_native_driver_details_and_actions(bool dark, bool mac) => fixture.Dispatch(() =>
    {
        using var tree = new TempTree();
        string driver = mac ? "macFUSE" : "WinFsp";
        var missing = new DesktopDriver(false, mac ? "FUSE-T or macFUSE" : driver,
            "Driver unavailable", "Install a supported driver.", new Uri("https://example.test/driver"));
        var installed = missing with { Available = true, DisplayName = driver, Status = $"{driver} is installed" };
        DesktopDriver probe = missing;
        string file = tree.PathOf("orthostreamxp.ini");
        var model = new AboutViewModel(() => probe, file);
        var page = new AboutView { DataContext = model };
        var window = ControlRendering.Show(page, dark, 820, 560);
        try
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(Text(page, "This computer").IsEffectivelyVisible);
            Assert.True(Text(page, $"Version {model.Version}").IsEffectivelyVisible);
            Assert.True(Text(page, file).IsEffectivelyVisible);
            Assert.True(page.TryFindResource("TextFillColorSecondaryBrush", window.ActualThemeVariant, out object? value));
            var version = Text(page, $"Version {model.Version}");
            Assert.Equal(((ISolidColorBrush)value!).Color, ((ISolidColorBrush)version.Foreground!).Color);
            var logo = page.GetVisualDescendants().OfType<Image>().Single(image => image.Width == 64);
            Assert.Equal(64, logo.Bounds.Height);
            Assert.NotNull(logo.Source);
            Assert.Same(model.OpenSettingsFile, Button(page, "Show the file").Command);
            Assert.Same(model.OpenProject, Button(page, "Project page on GitHub").Command);

            Assert.True(Text(page, missing.DisplayName).IsEffectivelyVisible);
            Assert.True(Text(page, missing.Status).IsEffectivelyVisible);
            var download = Button(page, missing.DownloadLabel);
            Assert.True(download.IsEffectivelyVisible);
            Assert.Same(model.GetDriver, download.Command);

            probe = installed;
            model.OnShown();
            Assert.True(Text(page, driver).IsEffectivelyVisible);
            Assert.True(Text(page, installed.Status).IsEffectivelyVisible);
            Assert.Equal(installed.DownloadLabel, download.Content);
            Assert.False(download.IsEffectivelyVisible);

            probe = missing;
            model.OnShown();
            Assert.True(download.IsEffectivelyVisible);
            using var frame = ControlRendering.Render(page);
            Assert.True(frame.Height > 0);
        }
        finally { window.Close(); }
    });

    private static TextBlock Text(Control root, string text) =>
        root.GetVisualDescendants().OfType<TextBlock>().First(block => block.Text == text);

    private static Button Button(Control root, string content) =>
        root.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, content));
}
