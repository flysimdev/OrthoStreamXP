using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OrthoGlobalXP.Geo;
using OrthoStreamXP.Gui;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class ViewsTests(HeadlessSession fixture)
{
    [Fact]
    public Task Sidebar_shows_the_news_dot_and_changes_the_active_page() => fixture.Dispatch(async () =>
    {
        using var tree = new TempTree();
        using var model = new MainViewModel(new TestFolderPicker(), startBackgroundWork: false, profileRoot: tree.Root);
        MainWindow window = null!;
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window = new MainWindow(model, () =>
        {
            window.Close();
            finished.TrySetResult();
        });
        window.Show();
        try
        {
            var news = model.Navigation.Single(item => item.Page == model.Addons);
            news.HasNews = true;
            var list = window.FindControl<ListBox>("NavigationList")!;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            var dot = Assert.Single(list.GetVisualDescendants().OfType<Ellipse>(), ellipse => ellipse.Name == "News" && ellipse.IsVisible);
            var row = dot.GetVisualAncestors().OfType<ListBoxItem>().First();
            Assert.Equal("Add-ons, something new", AutomationProperties.GetName(row));
            news.HasNews = false;
            Assert.False(dot.IsVisible);
            Assert.Equal("Add-ons", AutomationProperties.GetName(row));

            var log = model.Navigation.Single(item => item.Page == model.LogPage);
            list.SelectedItem = log;
            Assert.Same(log, model.SelectedNav);
            Assert.Same(model.LogPage, model.CurrentPage);
        }
        finally
        {
            window.RequestClose();
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(true);
            await model.StopBackgroundWorkAsync().ConfigureAwait(true);
        }
    });

    [Fact]
    public void Addon_status_places_and_tabs_keep_their_original_contract()
    {
        using var tree = new TempTree();
        using var http = new HttpClient();
        var model = new AddonsViewModel(http, () => tree.Root, tree.PathOf("addons"));
        var plugin = new AddonCard(model, new Addon("p", AddonKind.Plugin, "Plugin", "What it does.", "o/p", "Plugin", null, null))
        {
            Release = new AddonRelease("v2", new MeshAsset("p.zip", "https://example.test/p.zip", 1000)),
            Confirming = true,
        };
        plugin.SetPlaces([new AddonPlace(tree.PathOf("plugins"), new InstalledAddon("v1"))]);
        var livery = new AddonCard(model, new Addon("l", AddonKind.Livery, "Livery", "", "o/l", "Livery",
            "Laminar Research/Cessna 172 SP", null));
        livery.SetPlaces([]);
        var copies = new AddonCard(model, new Addon("c", AddonKind.Livery, "Copies", "", "o/c", "Copies",
            "Laminar Research/Cessna 172 SP", null, "Cessna_172SP.acf"));
        copies.SetPlaces([new AddonPlace(tree.PathOf("Cessna 172 SP"), null),
            new AddonPlace(tree.PathOf("REP - Cessna 172 SP"), new InstalledAddon("v2"))]);
        model.Plugins.Add(plugin);
        model.Liveries.Add(livery);
        model.Liveries.Add(copies);

        Assert.Equal("Update", plugin.InstallLabel);
        Assert.Equal("Update available: v1 → v2", plugin.Status);
        Assert.Equal("Livery · Cessna 172 SP", livery.KindText);
        Assert.Contains("Cessna 172 SP aircraft", livery.Status, StringComparison.Ordinal);
        Assert.True(copies.HasChoice);
        Assert.Equal("REP - Cessna 172 SP · installed v2", copies.Place?.Label);
        copies.Place = copies.Places[0];
        Assert.False(copies.IsInstalled);
        Assert.Equal("Cessna 172 SP · not installed", copies.Place?.Label);
        Assert.True(model.ShowPluginsHeading && model.ShowLiveriesHeading);
        model.Tab = 2;
        Assert.False(model.ShowPlugins);
        Assert.True(model.ShowLiveries && !model.ShowLiveriesHeading);
        model.Plugins.Clear();
        model.Tab = 1;
        Assert.Equal("No plugins yet.", model.EmptyTabText);
    }

    [Fact]
    public void Builder_selection_counts_picked_tiles_including_built_tiles()
    {
        using var tree = new TempTree();
        using var mount = new MountController();
        var model = new BuildSceneryViewModel(mount, () => null, () => tree.Root, _ => { },
            new SceneryBuildPreferencesStore(tree.PathOf("scenery-build.json")), new TestFolderPicker());
        TileCoordinate picked = new(50, 14), built = new(50, 15);
        model.Map.SetAvailable([picked, built]);
        model.Map.Select([picked, built], true);
        model.Map.SetBuilt([built]);

        Assert.Equal("2 tiles picked", model.SelectionText);
        Assert.True(model.IsPackagesFolder);
    }

    [Fact]
    public void City_label_edges_keep_the_same_overlap_policy()
    {
        var origin = new Avalonia.Rect(0, 0, 8, 8);
        Assert.True(Cities.Overlap(origin, new Avalonia.Rect(8, 4, 3, 3)));
        Assert.False(Cities.Overlap(origin, new Avalonia.Rect(8.1, 4, 3, 3)));
        Assert.NotEmpty(Cities.In(new GeoBounds(48, 13, 53, 16)));
    }
}
