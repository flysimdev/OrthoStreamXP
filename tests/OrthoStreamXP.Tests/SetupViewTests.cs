using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OrthoStreamXP.Gui;
using OrthoStreamXP.Setup;
using OrthoStreamXP.Textures;
using Rectangle = Avalonia.Controls.Shapes.Rectangle;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class SetupViewTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Setup_uses_the_driver_probe_and_rechecks_the_next_button(bool dark) => fixture.Dispatch(async () =>
    {
        using var diagnostics = new PageDiagnostics();
        using var tree = new TempTree();
        using var main = new MainViewModel(new TestFolderPicker(), false, tree.Root);
        var missing = new DesktopDriver(false, "FUSE-T or macFUSE", "Driver missing",
            "Install FUSE-T or macFUSE, then check again.", new Uri("https://example.test/fuse"));
        var installed = new DesktopDriver(true, "macFUSE", "Driver installed", "macFUSE is installed.", missing.DownloadUri);
        DesktopDriver current = missing;
        var model = new SetupViewModel(main, () => current);
        var page = new SetupView { DataContext = model };
        var window = ControlRendering.Show(page, dark, 1000, 650);
        try
        {
            foreach (var absent in new[] { missing, missing with { DisplayName = "WinFsp", Remediation = "Install WinFsp, then check again." } })
            {
                current = absent;
                model.CheckDriver.Execute(null);
                await MainWindowTests.Flush(window);
                var next = ButtonFor(page, model.Next);
                var check = ButtonFor(page, model.CheckDriver);
                var get = ButtonFor(page, model.GetDriver);
                var glyph = Assert.Single(page.GetVisualDescendants().OfType<TextBlock>(), text => text.Classes.Contains("DriverGlyph"));
                Assert.False(next.IsEffectivelyEnabled);
                Assert.True(next.IsDefault);
                Assert.True(check.IsEffectivelyVisible);
                Assert.True(get.IsEffectivelyVisible);
                Assert.Equal(absent.DownloadLabel, get.Content);
                Assert.True(Text(page, absent.Remediation).IsEffectivelyVisible);
                Assert.Equal(Icons.Warning, glyph.Text);
                MainWindowTests.AssertBrush(glyph, glyph.Foreground, "SystemFillColorCautionBrush");

                current = absent.DisplayName == "WinFsp" ? installed with { DisplayName = "WinFsp", Remediation = "WinFsp is installed." } : installed;
                await Activate(window, check);
                Assert.True(next.IsEffectivelyEnabled);
                Assert.False(check.IsEffectivelyVisible);
                Assert.False(get.IsEffectivelyVisible);
                Assert.True(Text(page, current.DisplayName).IsEffectivelyVisible);
                Assert.True(Text(page, current.Remediation).IsEffectivelyVisible);
                Assert.Equal(Icons.CheckMark, glyph.Text);
                MainWindowTests.AssertBrush(glyph, glyph.Foreground, "SystemFillColorSuccessBrush");
            }
        }
        finally
        {
            window.Close();
            model.Builder.Detach();
            await main.StopBackgroundWorkAsync();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Wizard_preserves_cache_edits_radio_choices_and_rerun_navigation(bool dark) => fixture.Dispatch(() =>
        MainWindowTests.WithShell(dark, async (window, main, _) =>
        {
            window.Width = 1200;
            window.Height = 900;
            var (xplane, packages) = SeedFolders(main);
            SettingsDocument settings = SettingsDocument.Load(main.SettingsPath);
            settings.Set("xplane", Path.Join(main.ProfileRoot, "invalid-xplane"));
            settings.Save();
            main.RunSetup();
            var model = main.Setup!;
            await MainWindowTests.Flush(window);
            var page = Assert.Single(window.GetVisualDescendants().OfType<SetupView>());
            Assert.Same(model, page.DataContext);
            Assert.Equal(window.RequestedThemeVariant, page.ActualThemeVariant);
            Assert.False(window.FindControl<Grid>("Pages")!.IsEffectivelyVisible);
            Assert.True(page.IsEffectivelyVisible);
            var next = ButtonFor(page, model.Next);
            var back = ButtonFor(page, model.Back);
            var finish = ButtonFor(page, model.Finish);
            Assert.False(back.IsEffectivelyEnabled);
            Assert.False(ButtonFor(page, model.Cancel).IsEffectivelyVisible);
            Assert.True(Text(page, "Welcome").IsEffectivelyVisible);
            var steps = page.GetVisualDescendants().OfType<StackPanel>().Where(panel => panel.Classes.Contains("SetupStage")).ToArray();
            Assert.Equal(6, steps.Length);
            var firstLabel = Assert.Single(steps[0].Children.OfType<TextBlock>());
            Assert.Equal(["1", ". ", "Welcome"], firstLabel.Inlines!.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text));
            MainWindowTests.AssertBrush(firstLabel, firstLabel.Foreground, "TextFillColorPrimaryBrush");
            var pending = Assert.Single(steps[1].Children.OfType<Rectangle>());
            MainWindowTests.AssertBrush(pending, pending.Fill, "ControlStrongFillColorDisabledBrush");
            using (var welcome = ControlRendering.Render(window))
                Assert.NotEqual(0, welcome.GetPixel(100, 130).Alpha);

            // The driver branch is exercised with deterministic fixtures above.
            model.Step = 1;
            await MainWindowTests.Flush(window);
            Assert.False(next.IsEffectivelyEnabled);
            string executable = OperatingSystem.IsMacOS() ? "X-Plane.app" : "X-Plane.exe";
            Assert.Contains(executable, model.XPlaneHint, StringComparison.Ordinal);
            Assert.Contains("Custom Scenery", Text(page, model.XPlaneHint).Text, StringComparison.Ordinal);
            var picker = Assert.IsType<TestFolderPicker>(main.FolderPicker);
            picker.Result.SetResult(xplane);
            await Activate(window, ButtonFor(page, model.BrowseXPlane));
            Assert.True(next.IsEffectivelyEnabled);
            Assert.Equal(1, picker.Calls);
            Assert.True(RadioFor(page, xplane).IsChecked);
            var done = Assert.Single(page.GetVisualDescendants().OfType<StackPanel>(), panel => panel.Classes.Contains("SetupStage") && panel.Classes.Contains("done"));
            var doneBar = Assert.Single(done.Children.OfType<Rectangle>());
            MainWindowTests.AssertBrush(doneBar, doneBar.Fill, "AccentFillColorDefaultBrush");

            await Activate(window, next);
            Assert.Equal(2, model.Step);
            Assert.True(Text(page, "Where are your scenery packages?").IsEffectivelyVisible);
            string packageExample = OperatingSystem.IsMacOS() ? "/Users/alex/OrthoPackages" : @"D:\OrthoPackages";
            Assert.Contains(packageExample, Text(page, SetupViewModel.PackageFolderExample).Text, StringComparison.Ordinal);
            Assert.True(RadioFor(page, packages).IsChecked);
            Assert.True(RadioFor(page, xplane).IsChecked);

            await Activate(window, next);
            Assert.Equal(3, model.Step);
            var cache = page.FindControl<TextBox>("CachePath")!;
            Assert.True(cache.IsEffectivelyVisible);
            Assert.True(next.IsEffectivelyEnabled);
            string original = model.CacheFolder;
            cache.Text = "relative";
            Assert.Equal(original, model.CacheFolder);
            await Activate(window, next);
            Assert.Equal(3, model.Step);
            Assert.False(next.IsEffectivelyEnabled);
            MainWindowTests.AssertBrush(Text(page, model.CacheHint), Text(page, model.CacheHint).Foreground, "SystemFillColorCriticalBrush");
            string explicitCache = Path.Join(main.ProfileRoot, "Explicit cache");
            cache.Text = explicitCache;
            await Until(() => model.CacheFolder == explicitCache);
            await MainWindowTests.Flush(window);
            Assert.True(next.IsEffectivelyEnabled);
            string latest = Path.Join(main.ProfileRoot, "Latest cache");
            cache.Text = latest;
            Assert.Equal(explicitCache, model.CacheFolder);
            Assert.True(cache.Focus());
            PressEnter(window);
            await MainWindowTests.Flush(window);
            Assert.Equal(latest, model.CacheFolder);
            Assert.Equal(4, model.Step);

            var testConnection = ButtonFor(page, model.ConnectionTest.Run);
            Assert.True(testConnection.IsEffectivelyVisible);
            Assert.Equal(model.ConnectionTest.RunText, testConnection.Content);
            var dynamic = model.Presets.Single(option => option.OffersBase);
            var dynamicRadio = RadioFor(page, dynamic.Title);
            await Activate(window, dynamicRadio);
            Assert.True(dynamicRadio.IsChecked);
            Assert.True(model.Preset.IsDynamic);
            Assert.True(RadioFor(page, packages).IsChecked);
            Assert.True(RadioFor(page, xplane).IsChecked);
            var baseChoice = Assert.Single(dynamicRadio.GetVisualDescendants().OfType<ComboBox>(),
                box => AutomationProperties.GetName(box) == "Dynamic base");
            baseChoice.SelectedItem = dynamic.Bases.First(option => option != dynamic.Base);
            Assert.Same(dynamic.Base, baseChoice.SelectedItem);
            var resolutions = Assert.Single(page.GetVisualDescendants().OfType<ComboBox>(),
                box => AutomationProperties.GetName(box) == $"{dynamic.Title} resolution");
            resolutions.SelectedItem = TextureResolution.Medium;
            await MainWindowTests.Flush(window);
            Assert.Same(TextureResolution.Medium, dynamic.Resolution);
            Assert.True(Text(dynamicRadio, dynamic.ResolutionText!).IsEffectivelyVisible);
            Assert.True(Text(dynamicRadio, dynamic.MemoryText).IsEffectivelyVisible);
            Assert.Contains(resolutions.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == TextureResolution.Medium.Label);
            Assert.Contains(baseChoice.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == dynamic.Base!.Name);

            await Activate(window, next);
            Assert.Equal(5, model.Step);
            Assert.False(next.IsEffectivelyVisible);
            Assert.True(finish.IsEffectivelyVisible);
            Assert.Equal(model.Summary, Text(page, model.Summary).Text);
            var startNow = Assert.Single(page.GetVisualDescendants().OfType<CheckBox>(), box => Equals(box.Content, "Start OrthoStreamXP now"));
            startNow.IsChecked = true;
            Assert.True(model.StartNow);
            startNow.IsChecked = false;

            File.WriteAllText(latest, "Block directory creation");
            await Activate(window, finish);
            Assert.Same(model, main.Setup);
            Assert.True(Text(page, Assert.IsType<string>(model.Error)).IsEffectivelyVisible);
            File.Delete(latest);
            await Activate(window, finish);
            Assert.Null(main.Setup);
            settings = SettingsDocument.Load(main.SettingsPath);
            Assert.Equal(latest, settings.Get("cache"));
            Assert.Equal(xplane, settings.Get("xplane"));
            Assert.Equal(packages, settings.Get("base-packages"));
            Assert.Equal(TextureResolution.Medium.Value, settings.Get(dynamic.Preset.ResolutionKey));
            Assert.Same(main.Home, main.CurrentPage);

            main.Show(main.LogPage);
            main.RunSetup();
            await MainWindowTests.Flush(window);
            var rerunModel = main.Setup!;
            Assert.True(rerunModel.IsRerun);
            var rerun = Assert.Single(window.GetVisualDescendants().OfType<SetupView>());
            Assert.NotSame(page, rerun);
            await Activate(window, ButtonFor(rerun, rerunModel.Cancel));
            Assert.Null(main.Setup);
            Assert.True(window.FindControl<Grid>("Pages")!.IsEffectivelyVisible);
            Assert.Same(main.LogPage, main.CurrentPage);
        }));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Embedded_builder_reveals_its_top_once_and_log_following_keeps_the_outer_offset(bool dark) => fixture.Dispatch(() =>
        MainWindowTests.WithShell(dark, async (window, main, _) =>
        {
            window.Width = 820;
            window.Height = 560;
            var (_, packages) = SeedFolders(main);
            main.BuildScenery.ShowStreetMap = false;
            main.RunSetup();
            var model = main.Setup!;
            model.Step = 2;
            await MainWindowTests.Flush(window);
            var page = Assert.Single(window.GetVisualDescendants().OfType<SetupView>());
            var builder = page.FindControl<BuildSceneryView>("BuilderView")!;
            var builderModel = model.Builder;
            Assert.Same(builderModel, builder.DataContext);
            Assert.NotSame(main.BuildScenery, builderModel);
            Assert.Equal(packages, builderModel.TargetFolder);
            Assert.False(builder.IsEffectivelyVisible);
            var outer = page.FindControl<ScrollViewer>("SetupScroller")!;
            var moves = new List<double>();
            outer.ScrollChanged += (_, e) =>
            {
                if (ReferenceEquals(e.Source, outer) && e.OffsetDelta.Y != 0) moves.Add(outer.Offset.Y);
            };
            var revealRects = new List<Rect>();
            builder.AddHandler(Control.RequestBringIntoViewEvent, (_, e) =>
            {
                if (ReferenceEquals(e.TargetObject, builder)) revealRects.Add(e.TargetRect);
            }, RoutingStrategies.Bubble, handledEventsToo: true);
            var reveal = ButtonFor(page, model.ShowBuilder);
            reveal.BringIntoView();
            await MainWindowTests.Flush(window);
            await Activate(window, reveal);
            Assert.True(builder.IsEffectivelyVisible);
            Assert.False(reveal.IsEffectivelyVisible);
            Assert.Equal(new Rect(0, 0, builder.Bounds.Width, 1), Assert.Single(revealRects));
            var viewport = Assert.Single(outer.GetVisualDescendants().OfType<ScrollContentPresenter>(), p => ReferenceEquals(p.TemplatedParent, outer));
            double builderTop = builder.TranslatePoint(default, viewport)!.Value.Y;
            Assert.InRange(builderTop, 0, outer.Viewport.Height);
            Assert.True(builderTop + builder.Bounds.Height > outer.Viewport.Height);
            Assert.True(outer.Extent.Height > outer.Viewport.Height);
            var map = builder.FindControl<TileMapView>("MapView")!;
            Assert.Same(builderModel.Map, map.Model);
            Assert.True(map.Bounds.Width > 0);
            Assert.False(map.ShowStreetMap);
            using (var capture = ControlRendering.Render(window))
                Assert.True(capture.Pixels.Distinct().Count() > 3);
            builderModel.ShowCities = false;
            Assert.True(main.BuildScenery.ShowCities);

            var log = builder.FindControl<ListBox>("LogLines")!;
            Assert.False(log.IsEffectivelyVisible);
            double baseline = outer.Offset.Y;
            moves.Clear();
            for (int i = 0; i < 50; i++) builderModel.BuildLog.Add($"line {i}");
            FlushLayout(window);
            Assert.True(log.IsEffectivelyVisible);
            Assert.Equal(baseline, outer.Offset.Y);
            Assert.Empty(moves);
            var inner = Assert.Single(log.GetVisualDescendants().OfType<ScrollViewer>());
            Assert.True(inner.Extent.Height > inner.Viewport.Height);
            Assert.True(inner.Offset.Y > 0);

            outer.Offset = new Vector(0, outer.Extent.Height);
            FlushLayout(window);
            AssertLastLogLine(log, inner, 49);
            outer.Offset = new Vector(0, 120);
            FlushLayout(window);
            moves.Clear();
            builderModel.BuildLog.Add("line 49");
            builderModel.BuildLog.Add("line 49");
            FlushLayout(window);
            Assert.Equal(120, outer.Offset.Y);
            Assert.Empty(moves);
            Assert.True(inner.Offset.Y > 0);
            outer.Offset = new Vector(0, outer.Extent.Height);
            FlushLayout(window);
            AssertLastLogLine(log, inner, 51);

            var region = builder.FindControl<TextBox>("RegionBox")!;
            region.BringIntoView();
            FlushLayout(window);
            builderModel.Regions.Text = "Georgia";
            Assert.True(region.Focus());
            FlushLayout(window);
            var popup = builder.FindControl<Popup>("RegionPopup")!;
            Assert.True(popup.IsOpen);
            double beforeWheel = outer.Offset.Y;
            var wheel = viewport.TranslatePoint(new Point(viewport.Bounds.Width - 5, viewport.Bounds.Height - 5), window)!.Value;
            window.MouseWheel(wheel, new Vector(0, -1));
            FlushLayout(window);
            Assert.True(outer.Offset.Y > beforeWheel);
            Assert.False(popup.IsOpen);
            region.BringIntoView();
            FlushLayout(window);
            var hit = region.TranslatePoint(new Point(20, region.Bounds.Height / 2), window)!.Value;
            window.MouseDown(hit, MouseButton.Left);
            window.MouseUp(hit, MouseButton.Left);
            FlushLayout(window);
            Assert.True(popup.IsOpen);
            PressEnter(window);
            FlushLayout(window);
            Assert.Equal(2, model.Step);
            Assert.False(popup.IsOpen);

            string newTarget = Path.Join(main.ProfileRoot, "adopted");
            Directory.CreateDirectory(Path.Join(newTarget, "OrthoNew", "Earth nav data"));
            var picker = Assert.IsType<TestFolderPicker>(main.FolderPicker);
            picker.Result.SetResult(newTarget);
            await Activate(window, ButtonFor(builder, builderModel.BrowseTarget));
            Assert.Equal(newTarget, builderModel.TargetFolder);
            Assert.False(builderModel.IsPackagesFolder);
            await Activate(window, ButtonFor(builder, builderModel.StreamFromTarget));
            Assert.True(builderModel.IsPackagesFolder);
            Assert.True(RadioFor(page, newTarget).IsChecked);
            Assert.Equal(packages, main.BuildScenery.TargetFolder);
            var next = ButtonFor(page, model.Next);
            var back = ButtonFor(page, model.Back);
            HomeViewTests.SetProperty(builderModel, nameof(builderModel.IsBuilding), true);
            await MainWindowTests.Flush(window);
            Assert.False(next.IsEffectivelyEnabled);
            Assert.False(back.IsEffectivelyEnabled);
            Assert.False(ButtonFor(page, model.BrowsePackages).IsEffectivelyEnabled);
            HomeViewTests.SetProperty(builderModel, nameof(builderModel.IsBuilding), false);
            await MainWindowTests.Flush(window);
            await Activate(window, next);
            Assert.Equal(3, model.Step);
            Assert.False(builder.IsEffectivelyVisible);
            await Activate(window, back);
            Assert.Equal(2, model.Step);
            Assert.Same(builderModel, builder.DataContext);
            Assert.True(builder.IsEffectivelyVisible);
            Assert.Equal(0, outer.Offset.Y);
            Assert.Single(revealRects);
            main.CloseSetup();
            await MainWindowTests.Flush(window);
            Assert.False(builder.IsAttachedToVisualTree());
        }));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Pending_cache_edits_do_not_cross_detach_or_context_replacement(bool dark) => fixture.Dispatch(async () =>
    {
        using var diagnostics = new PageDiagnostics();
        using var tree = new TempTree();
        using var main = new MainViewModel(new TestFolderPicker(), false, tree.Root);
        main.BuildScenery.ShowStreetMap = false;
        var first = new SetupViewModel(main) { Step = 3, CacheFolder = tree.PathOf("first") };
        var second = new SetupViewModel(main) { Step = 3, CacheFolder = tree.PathOf("second") };
        var page = new SetupView { DataContext = first };
        var window = ControlRendering.Show(page, dark, 1000, 650);
        try
        {
            var cache = page.FindControl<TextBox>("CachePath")!;
            Assert.Equal(first.CacheFolder, cache.Text);
            cache.Text = tree.PathOf("discard on detach");
            window.Content = null;
            window.Content = page;
            await MainWindowTests.Flush(window);
            Assert.Equal(first.CacheFolder, cache.Text);
            cache.Text = tree.PathOf("discard on replacement");
            page.DataContext = second;
            await MainWindowTests.Flush(window);
            Assert.Equal(second.CacheFolder, cache.Text);
            cache.Text = tree.PathOf("latest");
            await Until(() => second.CacheFolder == cache.Text);
            Assert.Equal(tree.PathOf("first"), first.CacheFolder);
            Assert.Equal(tree.PathOf("latest"), second.CacheFolder);
        }
        finally
        {
            window.Close();
            first.Builder.Detach();
            second.Builder.Detach();
            await main.StopBackgroundWorkAsync();
        }
    });

    private static (string XPlane, string Packages) SeedFolders(MainViewModel main)
    {
        string xplane = Path.Join(main.ProfileRoot, "X-Plane 12");
        string scenery = Path.Join(main.ProfileRoot, "Original packages");
        Directory.CreateDirectory(Path.Join(xplane, "Custom Scenery"));
        Directory.CreateDirectory(Path.Join(scenery, "OrthoFixture", "Earth nav data"));
        var document = SettingsDocument.Load(main.SettingsPath);
        document.Set("xplane", xplane);
        document.Set("base-packages", scenery);
        document.Save();
        return (xplane, scenery);
    }

    private static Button ButtonFor(Control parent, System.Windows.Input.ICommand command) =>
        Assert.Single(parent.GetVisualDescendants().OfType<Button>(), button => button.Command == command);

    private static RadioButton RadioFor(Control parent, string name) =>
        Assert.Single(parent.GetVisualDescendants().OfType<RadioButton>(), radio => AutomationProperties.GetName(radio) == name);

    private static TextBlock Text(Control parent, string text) =>
        Assert.Single(parent.GetVisualDescendants().OfType<TextBlock>(), label => label.Text == text);

    private static async Task Activate(Window window, Button button)
    {
        button.BringIntoView();
        await MainWindowTests.Flush(window);
        Assert.True(button.Focus());
        HomeViewTests.PressSpace(window);
        await MainWindowTests.Flush(window);
    }

    private static void PressEnter(TopLevel top)
    {
        top.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "");
        top.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "");
    }

    private static void FlushLayout(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static async Task Until(Func<bool> ready)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        while (!ready())
        {
            timeout.Token.ThrowIfCancellationRequested();
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background, timeout.Token);
        }
    }

    private static void AssertLastLogLine(ListBox log, ScrollViewer inner, int index)
    {
        var item = Assert.IsType<ListBoxItem>(log.ContainerFromIndex(index));
        Assert.Equal("line 49", item.Content);
        var viewport = Assert.Single(inner.GetVisualDescendants().OfType<ScrollContentPresenter>());
        var position = item.TranslatePoint(default, viewport)!.Value;
        Assert.InRange(position.Y, -1, viewport.Bounds.Height - item.Bounds.Height + 1);
    }
}
