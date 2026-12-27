using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using OrthoStreamXP.Gui;
using OrthoStreamXP.Setup;
using SkiaSharp;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class ViewsTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task All_page_hosts_render_with_their_bound_models(bool dark) => fixture.Dispatch(() =>
        MainWindowTests.WithShell(dark, async (window, main, _) =>
        {
            Size size = new(1200, 900);
            window.Width = size.Width;
            window.Height = size.Height;

            SeedProfile(main);
            // Keep both catalog loads in progress with local rows. The focused view tests
            // exercise completion using fake HTTP, and this shell never starts a request.
            HomeViewTests.SetProperty(main.Packages, nameof(main.Packages.Loading), true);
            HomeViewTests.SetProperty(main.Addons, nameof(main.Addons.Loading), true);
            var region = new RegionRow(main.Packages, new MeshRegion("eur", "1", [], []));
            main.Packages.Rows.Add(region);
            var plugin = new AddonCard(main.Addons,
                new Addon("fixture", AddonKind.Plugin, "Offline plugin", "Fixture", "local/plugin", "Plugin", null, null));
            main.Addons.Plugins.Add(plugin);
            const string logLine = "Offline matrix log line";
            main.LogPage.Lines.Add(new LogLine("12:00:00", "STEP", logLine));
            main.LogPage.Search = "Offline matrix";

            (IPage Model, Type View, string Heading)[] pages =
            [
                (main.Home, typeof(HomeView), "Home"),
                (main.Settings, typeof(SettingsView), "Settings"),
                (main.Cache, typeof(CacheView), "Cache"),
                (main.PackagesPage, typeof(PackagesView), "Packages"),
                (main.Scenery, typeof(SceneryView), "X-Plane Custom Scenery"),
                (main.Airports, typeof(AirportsView), "Airports"),
                (main.Addons, typeof(AddonsView), "Add-ons"),
                (main.LogPage, typeof(LogView), "Log"),
                (main.About, typeof(AboutView), "OrthoStreamXP"),
            ];
            var navigation = window.FindControl<ListBox>("NavigationList")!;
            Assert.Equal(pages.Select(entry => entry.Model), main.Navigation.Select(item => item.Page));
            await MainWindowTests.Flush(window);
            Assert.Equal(size, window.ClientSize);
            Assert.Equal(dark ? ThemeVariant.Dark : ThemeVariant.Light, window.ActualThemeVariant);
            Assert.Equal(Brushes.Transparent, window.Background);
            MainWindowTests.AssertBrush(window, window.TransparencyBackgroundFallback, "SolidBackgroundFillColorBaseBrush");
            var scrim = Assert.IsType<Border>(window.FindControl<Border>("BackdropScrim"));
            MainWindowTests.AssertBrush(window, scrim.Background, "SolidBackgroundFillColorBaseBrush");

            Control? previous = null;
            foreach (var (model, view, heading) in pages)
            {
                navigation.SelectedItem = main.Navigation.Single(item => item.Page == model);
                await MainWindowTests.Flush(window);
                Assert.Same(model, main.CurrentPage);
                var page = Assert.Single(window.GetVisualDescendants().OfType<UserControl>(),
                    control => control.IsEffectivelyVisible && control.GetType() == view);
                Assert.Same(model, page.DataContext);
                Assert.Null(previous?.GetVisualRoot());
                AssertPainted(window, Text(page, heading), dark);
                previous = page;

                switch (page)
                {
                    case HomeView:
                        AssertVisibleButton(page, main.Home.StartStop);
                        break;
                    case SettingsView settings:
                        await ExerciseSettingsTabs(window, settings, main.Settings);
                        break;
                    case CacheView:
                        AssertVisibleButton(page, main.Cache.ChangeFolder);
                        break;
                    case PackagesView packages:
                        await ExercisePackagesTabs(window, packages, main, region, dark);
                        break;
                    case SceneryView:
                        AssertVisibleButton(page, main.Scenery.Refresh);
                        break;
                    case AirportsView:
                        AssertVisibleButton(page, main.Airports.Refresh);
                        break;
                    case AddonsView addons:
                        AssertVisibleButton(page, main.Addons.OpenPlugins);
                        AssertVisible(Text(page, plugin.Name));
                        var tabs = addons.FindControl<TabControl>("KindTabs")!;
                        for (int tab = 0; tab < tabs.ItemCount; tab++)
                        {
                            tabs.SelectedIndex = tab;
                            await MainWindowTests.Flush(window);
                            Assert.Equal(tab, main.Addons.Tab);
                        }
                        break;
                    case LogView:
                        AssertVisible(Text(page, logLine));
                        break;
                    case AboutView:
                        AssertVisible(Text(page, $"Version {main.About.Version}"));
                        break;
                }
            }

            var setup = OpenSetup(main);
            await MainWindowTests.Flush(window);
            var wizard = VisiblePage<SetupView>(window, setup);
            Assert.False(previous!.IsEffectivelyVisible);
            string[] steps = ["Welcome", "Where is X-Plane?", "Where are your scenery packages?",
                "Where should OrthoStreamXP keep its textures?", "How sharp should the ground be?", "All set"];
            Assert.Equal(SetupViewModel.StepTitles.Length, steps.Length);
            for (int step = 0; step < steps.Length; step++)
            {
                setup.Step = step;
                await MainWindowTests.Flush(window);
                AssertPainted(window, Text(wizard, steps[step]), dark);
                AssertVisibleButton(wizard, setup.IsLastStep ? setup.Finish : setup.Next);

                if (step == 2)
                {
                    setup.ShowBuilder.Execute(null);
                    await MainWindowTests.Flush(window);
                    var builder = VisiblePage<BuildSceneryView>(wizard, setup.Builder);
                    Assert.NotSame(main.BuildScenery, builder.DataContext);
                    AssertPainted(window, Text(builder, setup.Builder.TargetFolder), dark);
                }
            }

            Size minimum = new(820, 560);
            Assert.Equal(minimum, new Size(window.MinWidth, window.MinHeight));
            window.Width = minimum.Width;
            window.Height = minimum.Height;
            await MainWindowTests.Flush(window);
            Assert.Equal(minimum, window.ClientSize);

            var content = window.Content;
            for (int cycle = 0; cycle < 2; cycle++)
            {
                window.Content = null;
                await MainWindowTests.Flush(window);
                Assert.Null(wizard.GetVisualRoot());
                window.Content = content;
                await MainWindowTests.Flush(window);
                wizard = VisiblePage<SetupView>(window, setup);
                AssertPainted(window, Text(wizard, steps[^1]), dark);
            }

            main.CloseSetup();
            await MainWindowTests.Flush(window);
            Assert.Null(wizard.GetVisualRoot());
            AssertPainted(window, Text(VisiblePage<AboutView>(window, main.About), "OrthoStreamXP"), dark);
            var replacement = OpenSetup(main);
            await MainWindowTests.Flush(window);
            Assert.NotSame(setup, replacement);
            AssertPainted(window, Text(VisiblePage<SetupView>(window, replacement), steps[0]), dark);
            main.CloseSetup();
        }));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Owned_dialogs_render_in_the_application_theme(bool dark) => fixture.Dispatch(() =>
        MainWindowTests.WithShell(dark, async (owner, _, _) =>
        {
            var app = Application.Current!;
            var previous = app.RequestedThemeVariant;
            app.RequestedThemeVariant = owner.ActualThemeVariant;
            try
            {
                var offer = UpdateOffer.ForApp("9.9.9", "1.0.0", "## What's new\n\n- **Feature.** What it does.");
                var update = new UpdateDialog(offer, _ => throw new InvalidOperationException("The matrix should never open a link."));
                await CaptureDialog(owner, update, offer, dialog =>
                {
                    Assert.Equal(new Size(600, 560), dialog.ClientSize);
                    AssertPainted(dialog, Text(dialog, offer.Heading), dark);
                });

                var message = new MessageDialogModel("OrthoStreamXP", "Offline matrix message", Severity.Info, CanCancel: false);
                await CaptureDialog(owner, new MessageDialog(message), message,
                    dialog => AssertPainted(dialog, Text(dialog, message.Message), dark));
            }
            finally
            {
                app.RequestedThemeVariant = previous;
            }
        }));

    private static async Task CaptureDialog(Window owner, Window dialog, object model, Action<Window> verify)
    {
        Task<bool> result = dialog.ShowDialog<bool>(owner);
        try
        {
            await MainWindowTests.Flush(dialog);
            Assert.Same(owner, dialog.Owner);
            Assert.Same(model, dialog.DataContext);
            Assert.Equal(owner.ActualThemeVariant, dialog.ActualThemeVariant);
            verify(dialog);
        }
        finally
        {
            dialog.Close(false);
            await result;
        }
    }

    private static async Task ExerciseSettingsTabs(Window window, SettingsView page, SettingsViewModel model)
    {
        var tabs = page.FindControl<TabControl>("Tabs")!;
        for (int index = 0; index < tabs.ItemCount; index++)
        {
            tabs.SelectedIndex = index;
            await MainWindowTests.Flush(window);
            Assert.Equal(index, model.Tab);
            var content = Assert.IsAssignableFrom<Control>(Assert.IsType<TabItem>(tabs.SelectedItem).Content);
            AssertVisible(content);
        }
    }

    private static async Task ExercisePackagesTabs(Window window, PackagesView page, MainViewModel main, RegionRow region, bool dark)
    {
        var tabs = page.FindControl<TabControl>("Tabs")!;
        Assert.Equal(PackagesPageViewModel.BuildTab, tabs.SelectedIndex);
        var builder = VisiblePage<BuildSceneryView>(page, main.BuildScenery);
        AssertPainted(window, Text(builder, main.BuildScenery.TargetFolder), dark);

        tabs.SelectedIndex = PackagesPageViewModel.DownloadTab;
        await MainWindowTests.Flush(window);
        Assert.Null(builder.GetVisualRoot());
        var regions = VisiblePage<RegionListView>(page, main.Packages);
        AssertPainted(window, Text(regions, region.Name), dark);
    }

    private static void SeedProfile(MainViewModel main)
    {
        var settings = SettingsDocument.Load(main.SettingsPath);
        string packages = Path.Join(main.ProfileRoot, "Packages");
        string xplane = Path.Join(main.ProfileRoot, "X-Plane 12");
        Directory.CreateDirectory(Path.Join(packages, "Offline scenery", "Earth nav data"));
        Directory.CreateDirectory(Path.Join(xplane, "Custom Scenery"));
        Directory.CreateDirectory(Path.Join(xplane, "Global Scenery", "X-Plane 12 Global Scenery", "Earth nav data"));
        settings.Set("cache", Path.Join(main.ProfileRoot, "Cache"));
        settings.Set("base-packages", packages);
        settings.Set("xplane", xplane);
        settings.Save();
        main.BuildScenery.ShowStreetMap = false;
    }

    private static SetupViewModel OpenSetup(MainViewModel main)
    {
        var setup = new SetupViewModel(main, () =>
            new DesktopDriver(true, "Test driver", "Available", "Ready", new Uri("https://example.test/driver")));
        setup.Builder.ShowStreetMap = false;
        HomeViewTests.SetProperty(main, nameof(main.Setup), setup);
        return setup;
    }

    private static T VisiblePage<T>(Control root, object model) where T : UserControl
    {
        var page = Assert.Single(root.GetVisualDescendants().OfType<T>(), view => view.IsEffectivelyVisible);
        Assert.Same(model, page.DataContext);
        AssertVisible(page);
        return page;
    }

    private static void AssertVisibleButton(Control page, System.Windows.Input.ICommand command) =>
        AssertVisible(Assert.Single(page.GetVisualDescendants().OfType<Button>(),
            button => button.Command == command && button.IsEffectivelyVisible));

    private static TextBlock Text(Control page, string text) =>
        Assert.Single(page.GetVisualDescendants().OfType<TextBlock>(),
            label => label.Text == text && label.IsEffectivelyVisible);

    private static void AssertVisible(Control control) =>
        Assert.True(control.IsEffectivelyVisible && control.Bounds.Width > 0 && control.Bounds.Height > 0,
            $"{control.GetType().Name} ({control.Name}) has unusable bounds {control.Bounds}.");

    private static void AssertPainted(Window window, TextBlock label, bool dark)
    {
        AssertVisible(label);
        var origin = label.TranslatePoint(default, window);
        Assert.NotNull(origin);
        using var frame = ControlRendering.Render(window);
        var labelBounds = new Rect(origin.Value, label.Bounds.Size);
        var crop = labelBounds.Intersect(new Rect(window.ClientSize));
        int x = (int)Math.Ceiling(crop.X), y = (int)Math.Ceiling(crop.Y);
        var region = new PixelRect(x, y, (int)Math.Floor(crop.Right) - x, (int)Math.Floor(crop.Bottom) - y);
        Assert.True(region.Width > 0 && region.Height > 0, $"'{label.Text}' is outside the rendered frame.");

        // Sample the bound label, so the shell or sidebar alone cannot satisfy the pixel check.
        int paper = ControlRendering.Count(frame, region, color => color.Alpha == 255 && (Shade(color) >= 128) != dark);
        int ink = ControlRendering.Count(frame, region, color => color.Alpha == 255 && (Shade(color) >= 128) == dark);
        Assert.True(ink > 8 && paper > ink, $"'{label.Text}' has {ink} ink and {paper} background pixels in {window.ActualThemeVariant}.");

        static int Shade(SKColor color) => (color.Red + color.Green + color.Blue) / 3;
    }
}
