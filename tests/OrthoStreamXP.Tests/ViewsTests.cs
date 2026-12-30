using System.Windows;

namespace OrthoStreamXP.Tests;

/// <summary>The window's pages load with its theme: a XAML mistake shows here, not as an error box at start.</summary>
public sealed class ViewsTests
{
    [Fact]
    public void Every_page_loads_with_the_theme()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
#pragma warning disable WPF0001
                app.ThemeMode = ThemeMode.Light;
#pragma warning restore WPF0001
                app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/orthostreamxp;component/Gui/Theme.xaml") });
                foreach (Type view in new[] { typeof(OrthoStreamXP.Gui.HomeView), typeof(OrthoStreamXP.Gui.SettingsView), typeof(OrthoStreamXP.Gui.CacheView), typeof(OrthoStreamXP.Gui.PackagesView), typeof(OrthoStreamXP.Gui.BuildSceneryView), typeof(OrthoStreamXP.Gui.AirportsView), typeof(OrthoStreamXP.Gui.AddonsView), typeof(OrthoStreamXP.Gui.LogView) })
                {
                    var page = (FrameworkElement)Activator.CreateInstance(view, nonPublic: true)!;
                    page.Measure(new Size(1200, 900));
                    page.Arrange(new Rect(0, 0, 1200, 900));
                }

                // The Add-ons page: a plugin installed with an update, a livery without its aircraft, one with two copies of it.
                using (var tree = new TempTree())
                {
                    var model = new OrthoStreamXP.Gui.AddonsViewModel(new HttpClient(), () => tree.Root, tree.PathOf("addons"));
                    var plugin = new OrthoStreamXP.Gui.AddonCard(model, new OrthoStreamXP.Setup.Addon("p", OrthoStreamXP.Setup.AddonKind.Plugin, "Plugin",
                        "What it does.", "o/p", "Plugin", null, null))
                    {
                        Release = new OrthoStreamXP.Setup.AddonRelease("v2", new OrthoStreamXP.Setup.MeshAsset("p.zip", "https://example.test/p.zip", 1000)),
                        Confirming = true,
                    };
                    plugin.SetPlaces([new OrthoStreamXP.Gui.AddonPlace(tree.PathOf("plugins"), new OrthoStreamXP.Setup.InstalledAddon("v1"))]);
                    var livery = new OrthoStreamXP.Gui.AddonCard(model, new OrthoStreamXP.Setup.Addon("l", OrthoStreamXP.Setup.AddonKind.Livery, "Livery",
                        "", "o/l", "Livery", "Laminar Research/Cessna 172 SP", null));
                    livery.SetPlaces([]);
                    var copies = new OrthoStreamXP.Gui.AddonCard(model, new OrthoStreamXP.Setup.Addon("c", OrthoStreamXP.Setup.AddonKind.Livery, "Copies",
                        "", "o/c", "Copies", "Laminar Research/Cessna 172 SP", null, "Cessna_172SP.acf"));
                    copies.SetPlaces([new OrthoStreamXP.Gui.AddonPlace(tree.PathOf("Cessna 172 SP"), null),
                        new OrthoStreamXP.Gui.AddonPlace(tree.PathOf("REP - Cessna 172 SP"), new OrthoStreamXP.Setup.InstalledAddon("v2"))]);
                    model.Plugins.Add(plugin);
                    model.Liveries.Add(livery);
                    model.Liveries.Add(copies);
                    var page = new OrthoStreamXP.Gui.AddonsView { DataContext = model };
                    page.Measure(new Size(1000, 900));
                    page.Arrange(new Rect(0, 0, 1000, 900));
                    page.UpdateLayout();
                    Assert.Equal("Update", plugin.InstallLabel);
                    Assert.Equal("Update available: v1 → v2", plugin.Status);
                    Assert.Equal("Livery · Cessna 172 SP", livery.KindText);
                    Assert.Contains("Cessna 172 SP aircraft", livery.Status, StringComparison.Ordinal);
                    // Opened on the copy that has it; the other copy is a choice away.
                    Assert.True(copies.HasChoice);
                    Assert.Equal("REP - Cessna 172 SP · installed v2", copies.Place?.Label);
                    copies.Place = copies.Places[0];
                    Assert.False(copies.IsInstalled);
                    Assert.Equal("Cessna 172 SP · not installed", copies.Place?.Label);

                    // The tabs: each kind alone, without its heading; a kind the catalog lacks says so.
                    Assert.True(model.ShowPluginsHeading && model.ShowLiveriesHeading);
                    model.Tab = 2;
                    page.UpdateLayout();
                    Assert.False(model.ShowPlugins);
                    Assert.True(model.ShowLiveries && !model.ShowLiveriesHeading);
                    model.Plugins.Clear();
                    model.Tab = 1;
                    Assert.Equal("No plugins yet.", model.EmptyTabText);
                }

                // The sidebar: a dot marks the page where something new waits, and goes with it.
                using (var tree = new TempTree())
                {
                    var page = new OrthoStreamXP.Gui.AddonsViewModel(new HttpClient(), () => null, tree.PathOf("addons"));
                    OrthoStreamXP.Gui.NavItem quiet = new("Airports", "\uE709", page), news = new("Add-ons", "\uEA86", page) { HasNews = true };
                    var entries = new System.Windows.Controls.StackPanel { Width = 220 };
                    foreach (OrthoStreamXP.Gui.NavItem item in new[] { quiet, news })
                        entries.Children.Add(new System.Windows.Controls.ListBoxItem { DataContext = item, Style = (Style)app.Resources["NavItem"] });
                    entries.Measure(new Size(220, 120));
                    entries.Arrange(new Rect(0, 0, 220, 120));
                    entries.UpdateLayout();
                    Visibility Dot(OrthoStreamXP.Gui.NavItem item)
                    {
                        var entry = entries.Children.OfType<System.Windows.Controls.ListBoxItem>().Single(e => e.DataContext == item);
                        return ((UIElement)entry.Template.FindName("News", entry)).Visibility;
                    }
                    Assert.Equal(Visibility.Collapsed, Dot(quiet));
                    Assert.Equal(Visibility.Visible, Dot(news));
                    Assert.Equal("Add-ons, something new", news.SpokenTitle);
                    news.HasNews = false;
                    Assert.Equal(Visibility.Collapsed, Dot(news));
                    Assert.Equal("Add-ons", news.SpokenTitle);
                }

                // The Build Scenery page with its model: its map drawn with picked and built tiles, in light and dark.
                using (var tree = new TempTree())
                {
#pragma warning disable WPF0001
                    foreach (ThemeMode theme in new[] { ThemeMode.Light, ThemeMode.Dark })
                    {
                        app.ThemeMode = theme;
#pragma warning restore WPF0001
                        var model = new OrthoStreamXP.Gui.BuildSceneryViewModel(new OrthoStreamXP.Gui.MountController(), () => null, () => tree.Root, _ => { },
                            new OrthoStreamXP.Setup.SceneryBuildPreferencesStore(tree.PathOf("scenery-build.json")));
                        OrthoGlobalXP.Geo.TileCoordinate picked = new(50, 14), built = new(50, 15);
                        model.Map.SetAvailable([picked, built]);
                        model.Map.Select([picked, built], true);
                        model.Map.SetBuilt([built]);
                        var page = new OrthoStreamXP.Gui.BuildSceneryView { DataContext = model };
                        page.Measure(new Size(1000, 900));
                        page.Arrange(new Rect(0, 0, 1000, 900));
                        page.UpdateLayout();
                        new System.Windows.Media.Imaging.RenderTargetBitmap(1000, 900, 96, 96, System.Windows.Media.PixelFormats.Pbgra32).Render(page);
                        Assert.Equal("2 tiles picked", model.SelectionText);
                        Assert.True(model.Photos.IsPackagesFolder);
                        Assert.DoesNotContain(Descendants<System.Windows.Controls.CheckBox>(page), c => c.Content is ("Tiles for streaming" or "World objects") && Shown(c));
                    }
                }

                // With the world objects offered too: a checkbox for each kind, the settings of those checked under Options, closed at first.
                using (var tree = new TempTree())
                {
                    var model = new OrthoStreamXP.Gui.BuildSceneryViewModel(new OrthoStreamXP.Gui.MountController(), () => tree.Root, () => tree.Root, _ => { },
                        new OrthoStreamXP.Setup.SceneryBuildPreferencesStore(tree.PathOf("scenery-build.json")),
                        new OrthoStreamXP.Gui.WorldObjectsTools(new OrthoStreamXP.Setup.SceneryObjectsPreferencesStore(tree.PathOf("scenery-objects.json")), tree.PathOf("downloads"), new OrthoStreamXP.Setup.SceneryObjectsWorker("missing.exe")) { Http = new PlayedGeofabrik() });
                    var page = new OrthoStreamXP.Gui.BuildSceneryView { DataContext = model };
                    void Render()
                    {
                        page.Measure(new Size(1000, 1300));
                        page.Arrange(new Rect(0, 0, 1000, 1300));
                        page.UpdateLayout();
                        new System.Windows.Media.Imaging.RenderTargetBitmap(1000, 1300, 96, 96, System.Windows.Media.PixelFormats.Pbgra32).Render(page);
                    }
                    bool HasText(string text) => Descendants<System.Windows.Controls.TextBlock>(page).Any(t => t.Text == text && Shown(t));

                    Render();
                    bool? Checked(string label) => Descendants<System.Windows.Controls.CheckBox>(page).Single(c => c.Content is string text && text == label && Shown(c)).IsChecked;
                    Assert.True(Checked("Tiles for streaming"));
                    Assert.False(Checked("World objects"));
                    Assert.False(model.Photos.CorrectsWater);
                    Assert.False(HasText("Folder of the tiles for streaming"));
                    ((System.Windows.Controls.Primitives.ToggleButton)page.FindName("OptionsButton")).IsChecked = true;
                    Render();
                    Assert.True(HasText("Folder of the tiles for streaming"));
                    Assert.False(HasText("Tree detail"));
                    const string TestedWith = "World objects are tested with tiles for streaming built here by OrthoStreamXP. With other packages they may not fit as well.";
                    Assert.False(HasText(TestedWith));

                    model.BuildObjects = true;
                    Assert.True(model.Photos.CorrectsWater);
                    Render();
                    Assert.True(HasText("Folder of the tiles for streaming") && HasText("Tree detail") && HasText(TestedWith));
                    System.Windows.Controls.ComboBox Choice(string name) => Descendants<System.Windows.Controls.ComboBox>(page).Single(c => System.Windows.Automation.AutomationProperties.GetName(c) == name && Shown(c));
                    Assert.Equal(2, Choice("Tree detail").SelectedValue);
                    Assert.Equal(OrthoLifeXP.Overture.MoreBuildings.Off, Choice("Buildings missing in OpenStreetMap").SelectedValue);
                    Choice("Buildings missing in OpenStreetMap").SelectedIndex = 2;
                    Assert.Equal(OrthoLifeXP.Overture.MoreBuildings.Medium, model.Objects!.MoreBuildings);
                    Render();
                    Assert.True(HasText(model.Objects.MoreBuildingsDetail));

                    model.BuildPhotos = false;
                    Render();
                    Assert.False(HasText("Folder of the tiles for streaming"));
                    Assert.True(HasText("Tree detail"));

                    // Once checked, the tiles with a newer map can be picked.
                    bool HasButton(string text) => Descendants<System.Windows.Controls.Button>(page).Any(b => b.Content is string t && t == text && Shown(b));
                    Assert.True(HasText("Downloaded maps") && HasText("Downloaded tree heights") && HasText("Downloaded extra buildings") && HasButton("Delete…") && !HasButton("Delete"));
                    Assert.True(HasButton("Check for newer maps") && !HasButton("Pick these tiles"));
                    PlayedGeofabrik.WriteBuilt(tree, ".", (new(51, 17), 100), (new(51, 16), 3));
                    Task check = System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(model.Objects!.CheckMapAsync);
                    while (!check.IsCompleted) System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                    Render();
                    Assert.True(HasButton("Pick these tiles") && HasText(model.Objects.MapCheckText));

                    // The guide: about the world objects only where they are offered.
                    Assert.True(HasButton("How it works"));
                    var photosOnly = new OrthoStreamXP.Gui.BuildSceneryViewModel(new OrthoStreamXP.Gui.MountController(), () => null, () => tree.Root, _ => { },
                        new OrthoStreamXP.Setup.SceneryBuildPreferencesStore(tree.PathOf("scenery-build.json")));
                    foreach (OrthoStreamXP.Gui.BuildSceneryViewModel shown in new[] { model, photosOnly })
                    {
                        var guide = new OrthoStreamXP.Gui.BuildGuide { DataContext = shown, Left = -20000, Top = -20000, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false };
                        guide.Show();
                        guide.UpdateLayout();
                        Assert.Equal(shown.HasChoice, Descendants<System.Windows.Controls.TextBlock>(guide).Any(t => t.Text == "Updating world objects" && Shown(t)));
                        Assert.Contains(Descendants<System.Windows.Controls.TextBlock>(guide), t => t.Text == "Step by step" && Shown(t));
                        guide.Close();
                    }
                }

                // The Build tab sits in the Packages page's scroller: its log following its last line does not scroll the page.
                using (var tree = new TempTree())
                {
                    var model = new OrthoStreamXP.Gui.BuildSceneryViewModel(new OrthoStreamXP.Gui.MountController(), () => null, () => tree.Root, _ => { },
                        new OrthoStreamXP.Setup.SceneryBuildPreferencesStore(tree.PathOf("scenery-build.json")));
                    var scroller = new System.Windows.Controls.ScrollViewer { Content = new OrthoStreamXP.Gui.BuildSceneryView { DataContext = model } };
                    var window = new Window
                    {
                        Content = scroller, Width = 1000, Height = 500, Left = -20000, Top = -20000,
                        WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false,
                    };
                    window.Show();
                    try
                    {
                        for (int i = 0; i < 50; i++) model.BuildLog.Add($"line {i}");
                        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                        Assert.True(scroller.ScrollableHeight > 0);
                        Assert.Equal(0, scroller.VerticalOffset);
                    }
                    finally
                    {
                        window.Close();
                    }
                }

                using (var tree = new TempTree())
                {
                    var first = OrthoStreamXP.Textures.TextureName.At(52.5, 30.5, "PX", 16);
                    var second = OrthoStreamXP.Textures.TextureName.At(52.5, 31.5, "PX", 16);
                    var map = new OrthoStreamXP.Gui.ImageryTextureMap();
                    map.ShowTextures([new(tree.PathOf("first.dds"), first, new(0), 0),
                        new(tree.PathOf("second.dds"), second, new(0), 0)]);
                    map.SelectAll(new HashSet<OrthoStreamXP.Setup.AreaName>());
                    Assert.Equal(2, map.Selected.Count);
                    var areas = new HashSet<OrthoStreamXP.Setup.AreaName> { new(52, 30) };
                    Assert.True(map.CanSelectAll(areas));
                    map.SelectAll(areas);
                    Assert.Equal(first, Assert.Single(map.Selected).Name);
                    Assert.False(map.CanSelectAll(areas));

                    map.ShowTextures([.. Enumerable.Range(0, 10).Select(index =>
                        new OrthoStreamXP.Setup.CachedImageryTexture(tree.PathOf($"preview-{index}.dds"),
                            first with { Col = first.Col + index * 16 }, new(0), 0))], new HashSet<OrthoStreamXP.Setup.AreaName>());
                    map.Measure(new Size(1000, 900));
                    map.Arrange(new Rect(0, 0, 1000, 900));
                    map.SelectAll(new HashSet<OrthoStreamXP.Setup.AreaName>());
                    Assert.Equal(10, map.VisibleTextures(null).Length);
                }

                // The update window, with notes and without.
                foreach (string? notes in new[] { "## What's new\n\n- **Feature.** What it does.\n\nA paragraph.", null })
                {
                    var offer = OrthoStreamXP.Gui.UpdateOffer.ForApp("9.9.9", "1.0.0", notes);
                    var dialog = new OrthoStreamXP.Gui.UpdateDialog(offer);
                    Assert.Equal("Update OrthoStreamXP", dialog.Title);
                    var content = (FrameworkElement)dialog.Content;
                    content.Measure(new Size(600, 560));
                    content.Arrange(new Rect(0, 0, 600, 560));
                    dialog.Close();
                }
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(error);
    }

    /// <summary>Neither it nor anything it is in is collapsed (the pages here are in no window, so IsVisible is always false).</summary>
    private static bool Shown(UIElement element)
    {
        for (DependencyObject? at = element; at is not null; at = System.Windows.Media.VisualTreeHelper.GetParent(at))
            if (at is UIElement { Visibility: not Visibility.Visible }) return false;
        return true;
    }

    /// <summary>The elements of a type under <paramref name="root"/>, in its visual tree.</summary>
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T found) yield return found;
            foreach (T below in Descendants<T>(child)) yield return below;
        }
    }
}
