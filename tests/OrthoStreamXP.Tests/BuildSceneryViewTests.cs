using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Logging;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OrthoGlobalXP.Geo;
using OrthoGlobalXP.Regions;
using OrthoGlobalXP.Scenery;
using OrthoStreamXP.Gui;
using OrthoStreamXP.Setup;
using SkiaSharp;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class BuildSceneryViewTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Attached_builder_renders_map_tiles_and_responds_to_map_actions(bool dark) => fixture.Dispatch(() =>
    {
        using var tree = new TempTree();
        using var mount = new MountController(tree.PathOf("settings.ini"));
        using var diagnostics = new DesktopDiagnostics();
        var model = Builder(tree, mount);
        TileCoordinate picked = new(50, 14), built = new(50, 15);
        model.Map.SetAvailable([picked, built]);
        model.Map.Select([picked, built], true);
        model.Map.SetBuilt([built]);
        var opened = new List<string>();
        var page = new BuildSceneryView(opened.Add) { DataContext = model };
        var window = ControlRendering.Show(page, dark, 1000, 900);
        try
        {
            Flush(window);
            Assert.Same(model, page.DataContext);
            Assert.Equal(dark ? ThemeVariant.Dark : ThemeVariant.Light, page.ActualThemeVariant);
            Assert.True(model.IsPackagesFolder);
            Assert.False(FindButton(page, "Stream from here").IsVisible);
            Assert.True(Text(page, "2 tiles picked").IsEffectivelyVisible);
            Assert.Equal(tree.Root, ToolTip.GetTip(Text(page, tree.Root)));
            Assert.True(Text(page, model.TargetFolderHelp).IsEffectivelyVisible);
            Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.EndsWith("not for redistribution.", StringComparison.Ordinal) == true);

            var map = page.FindControl<TileMapView>("MapView")!;
            Assert.Same(model.Map, map.Model);
            Assert.Same(model.Cities, map.Cities);
            Assert.Equal(458, map.Bounds.Height);
            Assert.True(map.Bounds.Width > 900);
            Assert.InRange(map.PixelsPerDegree, 10, 400);
            Assert.True(page.TryFindResource("SolidBackgroundFillColorSecondaryBrush", page.ActualThemeVariant, out object? background));
            Assert.Same(background, map.Background);

            using var image = Capture(page);
            SKColor selectedInk = At(image, 14.5, 50.5), builtInk = At(image, 15.5, 50.5);
            Assert.NotEqual(selectedInk, builtInk);
            SKColor backdrop = At(image, 13.92, 50.5);
            Assert.NotEqual(backdrop, selectedInk);
            Assert.NotEqual(backdrop, builtInk);
            window.RequestedThemeVariant = dark ? ThemeVariant.Light : ThemeVariant.Dark;
            Flush(window);
            using var otherTheme = Capture(page);
            Assert.NotEqual(backdrop, At(otherTheme, 13.92, 50.5));

            double scale = map.PixelsPerDegree;
            Activate(AccessibleButton(page, "Zoom in"));
            Assert.Equal(scale * 1.6, map.PixelsPerDegree, 6);
            Activate(AccessibleButton(page, "Zoom out"));
            Assert.Equal(scale, map.PixelsPerDegree, 6);
            map.CenterOn(0, 0, 25);
            Activate(AccessibleButton(page, "Show the picked tiles"));
            Assert.Equal(scale, map.PixelsPerDegree, 6);
            Point hover = map.TranslatePoint(map.ToScreen(15.5, 50.5), window)!.Value;
            window.MouseMove(hover);
            Flush(window);
            Assert.StartsWith("+50+015: built", model.HoverText, StringComparison.Ordinal);
            Assert.True(Text(page, model.HoverText).IsEffectivelyVisible);

            var cityCheck = CheckBox(page, "City names");
            cityCheck.IsChecked = false;
            Assert.False(model.ShowCities);
            Assert.False(map.ShowCities);
            var attribution = FindButton(page, "© OpenStreetMap contributors");
            Assert.False(attribution.IsVisible);
            map.StopStreetMap();
            CheckBox(page, "OpenStreetMap").IsChecked = true;
            Assert.True(model.ShowStreetMap);
            Assert.True(map.ShowStreetMap);
            Assert.True(attribution.IsEffectivelyVisible);
            Activate(attribution);
            Assert.Equal("https://www.openstreetmap.org/copyright", Assert.Single(opened));

            Assert.Same(model.ClearPicks, FindButton(page, "Clear").Command);
            model.ClearPicks.Execute(null);
            Flush(window);
            Assert.Empty(model.Map.Selected);
            Assert.True(Text(page, "No tiles picked").IsEffectivelyVisible);
            Assert.False(FindButton(page, "Build the picked tiles").IsEffectivelyEnabled);
            map.CenterOn(0, 0, 25);
            Activate(AccessibleButton(page, "Show the picked tiles"));
            Assert.Equal(25, map.PixelsPerDegree, 6);

            SKColor At(SKBitmap bitmap, double lon, double lat)
            {
                Point p = map.TranslatePoint(map.ToScreen(lon, lat), page)!.Value;
                return bitmap.GetPixel((int)p.X, (int)p.Y);
            }
        }
        finally
        {
            window.Close();
            model.Detach();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Build_log_follows_last_index_without_moving_the_page(bool dark) => fixture.Dispatch(() =>
    {
        using var tree = new TempTree();
        using var mount = new MountController(tree.PathOf("settings.ini"));
        using var diagnostics = new DesktopDiagnostics();
        var model = Builder(tree, mount);
        var page = new BuildSceneryView { DataContext = model };
        var scroller = Scroller(page);
        var window = ControlRendering.Show(scroller, dark, 1000, 500);
        try
        {
            Flush(window);
            var log = page.FindControl<ListBox>("LogLines")!;
            Assert.False(log.IsEffectivelyVisible);
            var outerMoves = new List<double>();
            scroller.ScrollChanged += (_, e) =>
            {
                if (ReferenceEquals(e.Source, scroller) && e.OffsetDelta.Y != 0) outerMoves.Add(scroller.Offset.Y);
            };
            for (int i = 0; i < 50; i++) model.BuildLog.Add($"line {i}");
            Flush(window);

            Assert.True(log.IsEffectivelyVisible);
            Assert.Equal(200, log.Bounds.Height);
            Assert.Equal(12, log.FontSize);
            Assert.True(scroller.Extent.Height > scroller.Viewport.Height && scroller.Viewport.Height > 0);
            Assert.Equal(0d, scroller.Offset.Y);
            Assert.Empty(outerMoves);
            var inner = InnerScroller(log);
            Assert.True(inner.Extent.Height > inner.Viewport.Height && inner.Viewport.Height > 0);
            Assert.True(inner.Offset.Y > 0);
            RevealLog(window, scroller);
            AssertLastLineVisible(log, inner, 49, "line 49");
            outerMoves.Clear();

            scroller.Offset = new Vector(0, 100);
            inner.Offset = default;
            Flush(window);
            Assert.Equal(100d, Assert.Single(outerMoves));
            outerMoves.Clear();
            model.BuildLog.Add("line 49");
            model.BuildLog.Add("line 49");
            Flush(window);
            Assert.Equal(100d, scroller.Offset.Y);
            Assert.Empty(outerMoves);
            Assert.True(inner.Offset.Y > 0);

            window.MouseWheel(new Point(995, 350), new Vector(0, -1));
            Flush(window);
            Assert.True(scroller.Offset.Y > 100);
            Assert.NotEmpty(outerMoves);
            RevealLog(window, scroller);
            AssertLastLineVisible(log, inner, 51, "line 49");
        }
        finally
        {
            window.Close();
            model.Detach();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Search_uses_the_actual_Georgia_item_and_keeps_editor_focus(bool dark) => fixture.Dispatch(async () =>
    {
        using var tree = new TempTree();
        using var mount = new MountController(tree.PathOf("settings.ini"));
        using var diagnostics = new DesktopDiagnostics();
        var model = Builder(tree, mount);
        var page = new BuildSceneryView { DataContext = model };
        var next = new Button { Content = "Next", IsDefault = true };
        int nextClicks = 0;
        next.Click += (_, _) => nextClicks++;
        var window = ControlRendering.Show(new StackPanel { Children = { next, page } }, dark, 1000, 900);
        try
        {
            var editor = page.FindControl<TextBox>("RegionBox")!;
            var popup = page.FindControl<Popup>("RegionPopup")!;
            var list = page.FindControl<ListBox>("RegionList")!;
            Assert.True(editor.Focus());
            Flush(window);
            Assert.True(popup.IsOpen);
            Assert.Same(editor, popup.PlacementTarget);
            Assert.Equal(4, popup.VerticalOffset);
            Assert.Equal(editor.Bounds.Width, popup.Width);
            Assert.False(popup.IsLightDismissEnabled);
            Assert.True(list.Bounds.Height is > 0 and <= 320);
            Assert.IsType<VirtualizingStackPanel>(list.ItemsPanelRoot);

            window.KeyTextInput("Georg");
            Assert.Empty(model.Regions.Text);
            window.KeyTextInput("ia");
            await Until(() => model.Regions.Text == "Georgia").ConfigureAwait(true);
            Flush(window);
            Assert.True(popup.IsOpen);
            var country = model.Regions.Matches.Single(r => r.Title == "Georgia" && r.Region.Kind == RegionKind.Country);
            var state = model.Regions.Matches.Single(r => r.Title == "Georgia" && r.Region.Kind == RegionKind.State);
            Assert.Same(country, list.SelectedItem);
            Assert.False(Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0)).Focusable);
            Assert.True(Text(list, state.Detail).IsEffectivelyVisible);
            list.SelectedIndex = list.ItemCount - 1;
            KeyPress(window, Key.Down);
            Assert.Equal(list.ItemCount - 1, list.SelectedIndex);
            list.SelectedItem = country;

            KeyPress(window, Key.Up);
            Assert.Same(country, list.SelectedItem);
            KeyPress(window, Key.Down);
            Assert.Same(state, list.SelectedItem);
            KeyPress(window, Key.Enter);
            Flush(window);
            Assert.False(popup.IsOpen);
            Assert.Same(state, model.Regions.Selected);
            Assert.True(editor.IsFocused);
            Assert.Equal("Georgia", editor.Text);
            Assert.Equal("Georgia".Length, editor.CaretIndex);
            Assert.Equal(0, nextClicks);

            TileCoordinate tile = state.Region.Tiles[0];
            model.Map.SetAvailable([tile]);
            KeyPress(window, Key.Enter);
            Flush(window);
            Assert.Contains(tile, model.Map.Selected);
            Assert.Equal(0, nextClicks);
            Click(window, FindButton(page, "Unpick"));
            Assert.Empty(model.Map.Selected);
            Assert.True(editor.Focus());
            KeyPress(window, Key.Escape);
            KeyPress(window, Key.Down);
            Assert.True(popup.IsOpen);

            var row = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
            var popupRoot = TopLevel.GetTopLevel(row)!;
            ClickAt(popupRoot, row.TranslatePoint(row.Bounds.Center - row.Bounds.Position, popupRoot)!.Value);
            Flush(window);
            Assert.False(popup.IsOpen);
            Assert.Same(country, model.Regions.Selected);
            Assert.True(editor.IsFocused);
            Click(window, editor);
            Assert.True(popup.IsOpen);
            KeyPress(window, Key.Escape);
            Assert.False(popup.IsOpen);
            Assert.Equal("Georgia", editor.Text);

            editor.SelectAll();
            window.KeyTextInput("no such region 123");
            await Until(() => model.Regions.Text == "no such region 123").ConfigureAwait(true);
            Flush(window);
            Assert.Empty(model.Regions.Matches);
            Assert.Null(model.Regions.Selected);
            Assert.False(popup.IsOpen);
            Assert.False(FindButton(page, "Pick").IsEffectivelyEnabled);
        }
        finally
        {
            window.Close();
            model.Detach();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Popup_dismissal_tracks_outer_scroll_focus_and_owner_and_blocks_late_reopen(bool dark) => fixture.Dispatch(async () =>
    {
        using var tree = new TempTree();
        using var mount = new MountController(tree.PathOf("settings.ini"));
        using var diagnostics = new DesktopDiagnostics();
        var model = Builder(tree, mount);
        var page = new BuildSceneryView { DataContext = model };
        var scroller = Scroller(page);
        var outside = new Border { Height = 40, Background = Brushes.Transparent };
        int outsidePresses = 0;
        outside.PointerPressed += (_, e) => { outsidePresses++; e.Handled = true; };
        var window = ControlRendering.Show(new DockPanel { Children = { outside, scroller } }, dark, 1000, 500);
        DockPanel.SetDock(outside, Dock.Top);
        try
        {
            var editor = page.FindControl<TextBox>("RegionBox")!;
            var popup = page.FindControl<Popup>("RegionPopup")!;
            var list = page.FindControl<ListBox>("RegionList")!;
            Assert.True(editor.Focus());
            Flush(window);
            Assert.True(popup.IsOpen);

            var resultsScroller = InnerScroller(list);
            resultsScroller.Offset = new Vector(0, 200);
            Flush(window);
            Assert.True(resultsScroller.Offset.Y > 0);
            var scrollbar = resultsScroller.GetVisualDescendants().OfType<ScrollBar>()
                .Single(bar => bar.Orientation == Avalonia.Layout.Orientation.Vertical);
            Click(TopLevel.GetTopLevel(scrollbar)!, scrollbar);
            Flush(window);
            Assert.True(editor.IsFocused);
            Assert.True(popup.IsOpen);
            foreach (int line in Enumerable.Range(0, 50)) model.BuildLog.Add($"line {line}");
            Flush(window);
            Assert.True(InnerScroller(page.FindControl<ListBox>("LogLines")!).Offset.Y > 0);
            Assert.True(popup.IsOpen);
            Assert.Equal(0d, scroller.Offset.Y);

            window.KeyTextInput("Georgia");
            Click(window, outside);
            Assert.False(popup.IsOpen);
            Assert.Equal(1, outsidePresses);
            Assert.True(editor.IsFocused);
            await Until(() => model.Regions.Text == "Georgia").ConfigureAwait(true);
            Flush(window);
            Assert.False(popup.IsOpen);
            Click(window, editor);
            Assert.True(popup.IsOpen);

            scroller.Offset = new Vector(0, 24);
            Flush(window);
            Assert.False(popup.IsOpen);
            Click(window, editor);
            Assert.True(popup.IsOpen);
            Deactivate(window);
            Assert.False(popup.IsOpen);
            Click(window, editor);
            Assert.True(popup.IsOpen);
            scroller.IsVisible = false;
            Assert.False(popup.IsOpen);
            scroller.IsVisible = true;
            Flush(window);
            Click(window, editor);
            Assert.True(popup.IsOpen);
            Assert.True(FindButton(page, "Choose…").Focus());
            Flush(window);
            Assert.False(popup.IsOpen);
        }
        finally
        {
            window.Close();
            model.Detach();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Model_replacement_and_reattachment_rebind_map_search_and_log(bool dark) => fixture.Dispatch(async () =>
    {
        using var tree = new TempTree();
        using var mount = new MountController(tree.PathOf("settings.ini"));
        using var diagnostics = new DesktopDiagnostics();
        var first = Builder(tree, mount, "first.json");
        var second = Builder(tree, mount, "second.json");
        first.Regions.Text = "Georgia";
        second.Regions.Text = "Austria";
        var page = new BuildSceneryView { DataContext = first };
        var originalScroller = Scroller(page);
        var original = ControlRendering.Show(originalScroller, dark, 1000, 900);
        try
        {
            var editor = page.FindControl<TextBox>("RegionBox")!;
            var popup = page.FindControl<Popup>("RegionPopup")!;
            var map = page.FindControl<TileMapView>("MapView")!;
            var log = page.FindControl<ListBox>("LogLines")!;
            Assert.True(editor.Focus());
            editor.SelectAll();
            original.KeyTextInput("old pending query");
            first.BuildLog.Add("old pending log");

            page.DataContext = null;
            Assert.False(popup.IsOpen);
            page.DataContext = second;
            for (int i = 0; i < 50; i++) second.BuildLog.Add($"new {i}");
            Flush(original);
            Assert.Equal("Austria", editor.Text);
            RevealLog(original, originalScroller);
            AssertLastLineVisible(log, InnerScroller(log), 49, "new 49");
            Assert.Same(second.Map, map.Model);
            Assert.Equal(10, map.PixelsPerDegree, 6);

            TileCoordinate oldTile = first.Regions.Selected!.Region.Tiles[0];
            first.Map.SetAvailable([oldTile]);
            first.PickRegion.Execute(null);
            Assert.Equal(10, map.PixelsPerDegree, 6);
            first.Regions.Text = "Germany";
            Assert.Equal("Austria", editor.Text);

            originalScroller.Content = null;
            Flush(original);
            Assert.False(popup.IsOpen);
            second.BuildLog.Add("while detached");
            var reopenedScroller = Scroller(page);
            var reopened = ControlRendering.Show(reopenedScroller, dark, 1000, 900);
            try
            {
                Flush(reopened);
                RevealLog(reopened, reopenedScroller);
                AssertLastLineVisible(log, InnerScroller(log), 50, "while detached");
                reopenedScroller.Offset = default;
                Flush(reopened);
                Assert.True(editor.Focus());
                Flush(reopened);
                Assert.True(popup.IsOpen);
                Deactivate(original);
                Assert.True(popup.IsOpen);
                editor.SelectAll();
                reopened.KeyTextInput("Poland");
                await Until(() => second.Regions.Text == "Poland").ConfigureAwait(true);
                Assert.Equal("Germany", first.Regions.Text);

                TileCoordinate newTile = second.Regions.Selected!.Region.Tiles[0];
                second.Map.SetAvailable([newTile]);
                second.PickRegion.Execute(null);
                Flush(reopened);
                Assert.True(map.PixelsPerDegree > 10);
                Assert.Contains(newTile, second.Map.Selected);
                RevealLog(reopened, reopenedScroller);
                AssertLastLineVisible(log, InnerScroller(log), 51, second.BuildLog[51]);
            }
            finally
            {
                reopened.Close();
            }
        }
        finally
        {
            original.Close();
            first.Detach();
            second.Detach();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Target_and_build_controls_follow_mount_picker_and_failed_build(bool dark) => fixture.Dispatch(async () =>
    {
        using var tree = new TempTree();
        using var diagnostics = new DesktopDiagnostics();
        string xplane = tree.PathOf("simulator");
        string packages = tree.PathOf("packages");
        string target = tree.PathOf("builder output");
        Directory.CreateDirectory(tree.PathOf("simulator/Custom Scenery"));
        Directory.CreateDirectory(tree.PathOf("packages/One/Earth nav data"));
        Directory.CreateDirectory(target);
        string earthNavData = GlobalScenery.EarthNavDataOf(xplane);
        tree.WriteText(Path.GetRelativePath(tree.Root, Path.Join(earthNavData, "+50+010", "+50+014.dsf")), "not a DSF");
        string settings = tree.WriteText("settings.ini", $"""
            base-packages = {packages}
            cache = {tree.PathOf("cache")}
            xplane = {xplane}
            track-aircraft = off
            log-output = none
            """);
        var driver = new MountSessionTests.Driver();
        using var mount = new MountController(settings, () => driver);
        var store = new SceneryBuildPreferencesStore(tree.PathOf("scenery-build.json"));
        store.Save(new SceneryBuildPreferences { ShowStreetMap = false, TargetFolder = target });
        var picker = new TestFolderPicker();
        var model = new BuildSceneryViewModel(mount, () => xplane, () => packages, folder => packages = folder, store, picker);
        var page = new BuildSceneryView { DataContext = model };
        var scroller = Scroller(page);
        var window = ControlRendering.Show(scroller, dark, 820, 560);
        LogOutput previousLog = Log.ConsoleEnabled ? LogOutput.Console : LogOutput.None;
        bool detailed = Log.Detailed;
        try
        {
            model.OnShown();
            await Until(() => model.Map.AvailableCount == 1).ConfigureAwait(true);
            var tile = new TileCoordinate(50, 14);
            var build = FindButton(page, "Build the picked tiles");
            var stop = FindButton(page, "Stop");
            var choose = FindButton(page, "Choose…");
            var streamHere = FindButton(page, "Stream from here");
            var open = FindButton(page, "Open");
            var progress = Assert.Single(page.GetVisualDescendants().OfType<ProgressBar>());
            Flush(window);
            Assert.True(Text(page, model.SceneryText).IsEffectivelyVisible);
            Assert.Same(model.OpenTarget, open.Command);
            Assert.Equal(target, ToolTip.GetTip(Text(page, target)));
            Assert.True(Text(page, model.TargetNote).IsEffectivelyVisible);
            Assert.True(streamHere.IsEffectivelyEnabled);
            Assert.False(build.IsEffectivelyEnabled);
            Assert.False(stop.IsVisible);
            Assert.False(progress.IsVisible);

            model.Map.Select([tile], true);
            await mount.StartAsync().WaitAsync(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken).ConfigureAwait(true);
            Flush(window);
            Assert.True(mount.IsRunning);
            Assert.True(Text(page, model.RunningNote).IsEffectivelyVisible);
            Assert.EndsWith("(stop streaming first).", model.TargetNote, StringComparison.Ordinal);
            Assert.False(streamHere.IsEffectivelyEnabled);
            Assert.True(build.IsEffectivelyEnabled);

            (bool ChooseEnabled, bool StopVisible, bool ProgressVisible, double Maximum)? duringBuild = null;
            void CaptureBuildingState(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(BuildSceneryViewModel.IsIdle) && model.IsBuilding)
                    duringBuild = (choose.IsEffectivelyEnabled, stop.IsVisible, progress.IsVisible, progress.Maximum);
            }
            Assert.Same(model.Stop, stop.Command);
            model.PropertyChanged += CaptureBuildingState;
            try
            {
                await Assert.IsType<AsyncRelayCommand>(build.Command).ExecuteAsync()
                    .WaitAsync(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken).ConfigureAwait(true);
            }
            finally
            {
                model.PropertyChanged -= CaptureBuildingState;
            }
            Assert.Equal((false, true, true, 1d), duringBuild);
            Flush(window);
            Assert.Contains("1 failed", model.Status, StringComparison.Ordinal);
            Assert.True(Text(page, model.Status).IsEffectivelyVisible);
            Assert.Contains(model.BuildLog, line => line.Contains("+50+014 failed", StringComparison.Ordinal));
            Assert.False(progress.IsVisible);
            Assert.False(stop.IsVisible);
            Assert.True(choose.IsEffectivelyEnabled);
            Assert.True(build.IsEffectivelyEnabled);

            await mount.StopAsync().WaitAsync(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken).ConfigureAwait(true);
            Flush(window);
            Assert.True(mount.IsStopped);
            Assert.True(streamHere.IsEffectivelyEnabled);
            string newTarget = tree.PathOf("another builder output");
            Directory.CreateDirectory(newTarget);
            Task pick = Assert.IsType<AsyncRelayCommand>(choose.Command).ExecuteAsync();
            Assert.Equal(1, picker.Calls);
            picker.Result.SetResult(newTarget);
            await pick.WaitAsync(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken).ConfigureAwait(true);
            Flush(window);
            Assert.Equal(newTarget, ToolTip.GetTip(Text(page, newTarget)));
            streamHere.Command!.Execute(null);
            Flush(window);
            Assert.Equal(newTarget, packages);
            Assert.True(model.IsPackagesFolder);
            Assert.False(streamHere.IsVisible);
        }
        finally
        {
            window.Close();
            model.Detach();
            try { await mount.StopAsync().ConfigureAwait(true); }
            finally { Log.Configure(previousLog, null, detailed); }
        }
    });

    private static BuildSceneryViewModel Builder(TempTree tree, MountController mount, string file = "scenery-build.json")
    {
        var store = new SceneryBuildPreferencesStore(tree.PathOf(file));
        store.Save(new SceneryBuildPreferences { ShowStreetMap = false });
        return new BuildSceneryViewModel(mount, () => null, () => tree.Root, _ => { }, store, new TestFolderPicker());
    }

    private static ScrollViewer Scroller(Control content) => new()
    {
        Content = content, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };

    private static ScrollViewer InnerScroller(ListBox list) => list.GetVisualDescendants().OfType<ScrollViewer>().Single();

    private static void RevealLog(Window window, ScrollViewer page)
    {
        page.Offset = new Vector(0, page.Extent.Height);
        Flush(window);
    }

    private static void AssertLastLineVisible(ListBox log, ScrollViewer scroller, int index, string expected)
    {
        Assert.Equal(index + 1, log.ItemCount);
        var row = Assert.IsType<ListBoxItem>(log.ContainerFromIndex(index));
        Assert.Equal(expected, row.Content);
        Assert.Equal(new Thickness(12, 1), row.Padding);
        Assert.Equal(0d, row.MinHeight);
        Assert.Equal(default, row.Margin);
        var viewport = scroller.GetVisualDescendants().OfType<ScrollContentPresenter>().Single();
        Point top = row.TranslatePoint(default, viewport)!.Value;
        Assert.True(top.Y >= -1 && top.Y + row.Bounds.Height <= viewport.Bounds.Height + 1,
            $"Last row starts at {top.Y}, height {row.Bounds.Height}, viewport {viewport.Bounds.Height}");
    }

    private static void Flush(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static async Task Until(Func<bool> ready)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        while (!ready())
        {
            timeout.Token.ThrowIfCancellationRequested();
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background, timeout.Token);
        }
    }

    private static void ClickAt(TopLevel root, Point point)
    {
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
    }

    private static void Click(TopLevel root, Control control) =>
        ClickAt(root, control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value);

    private static void KeyPress(TopLevel root, Key key)
    {
        root.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, "");
        root.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, "");
    }

    // Headless has no window manager to deliver a platform deactivation notification.
    private static void Deactivate(Window window) =>
        typeof(WindowBase).GetMethod("HandleDeactivated", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);

    private static void Activate(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static Button AccessibleButton(Control root, string name) =>
        root.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == name);

    private static Button FindButton(Control root, string text) =>
        root.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, text));

    private static CheckBox CheckBox(Control root, string text) =>
        root.GetVisualDescendants().OfType<CheckBox>().Single(b => Equals(b.Content, text));

    private static TextBlock Text(Control root, string text) =>
        root.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == text);

    private static SKBitmap Capture(Control page)
    {
        using var bitmap = new RenderTargetBitmap(new PixelSize(1000, 900), new Vector(96, 96));
        bitmap.Render(page);
        using var png = new MemoryStream();
        bitmap.Save(png);
        png.Position = 0;
        return SKBitmap.Decode(png);
    }

    private sealed class DesktopDiagnostics : ILogSink, IDisposable
    {
        private readonly ILogSink? _previous = Logger.Sink;
        private readonly List<string> _issues = [];

        private readonly Func<Action, bool>? _previousCommandDispatch = ObservedCommand.PostToUi;

        public DesktopDiagnostics()
        {
            Logger.Sink = this;
            ObservedCommand.PostToUi = action =>
            {
                Dispatcher.UIThread.Post(action);
                return true;
            };
        }

        public bool IsEnabled(LogEventLevel level, string area) =>
            level >= LogEventLevel.Warning && area is LogArea.Binding or LogArea.Control;

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate) =>
            Log(level, area, source, messageTemplate, []);

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
        {
            if (IsEnabled(level, area)) _issues.Add($"{area}: {messageTemplate} [{string.Join(", ", propertyValues)}]");
        }

        public void Dispose()
        {
            ObservedCommand.PostToUi = _previousCommandDispatch;
            Logger.Sink = _previous;
            Assert.Empty(_issues);
        }
    }
}
