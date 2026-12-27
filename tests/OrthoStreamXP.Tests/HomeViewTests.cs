using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Avalonia.Media;
using OrthoStreamXP.Gui;
using OrthoStreamXP.Setup;
using OrthoStreamXP.Tuning;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class HomeViewTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Report_stat_kinds_map_to_the_bundled_face(bool dark) => fixture.Dispatch(() =>
    {
        DateTime end = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var report = new FlightReport(end.AddMinutes(-5), end, "", []);
        var stats = ReportSummary.Stats(report);
        Assert.Equal(["Flight", "Sharp scenery", "Downloaded", "Textures built"], stats.Select(stat => stat.Title));
        Assert.Equal([ReportStatKind.Flight, ReportStatKind.SharpScenery, ReportStatKind.Downloaded, ReportStatKind.TexturesBuilt],
            stats.Select(stat => stat.Kind));
        var variant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        Assert.True(Application.Current!.TryFindResource("IconFont", variant, out object? resource));
        var font = Assert.IsType<FontFamily>(resource);
        Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(font), out IGlyphTypeface? face));
        Assert.Equal("FluentSystemIcons-Regular", face!.FamilyName);
        string[] glyphs = [.. stats.Select(stat => new ReportStatRow(stat).Glyph)];
        Assert.Equal([Icons.Airplane, Icons.Photo, Icons.Download, Icons.World], glyphs);
        foreach (string glyph in glyphs)
            Assert.NotEqual(0, face.GetGlyph((uint)Assert.Single(glyph.EnumerateRunes().ToArray()).Value));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Shell_dashboard_binds_controls_styles_notices_and_rolls_back_a_failed_toggle(bool dark) => fixture.Dispatch(() =>
        MainWindowTests.WithShell(dark, async (window, model, _) =>
        {
            window.Width = 1200;
            window.Height = 900;
            var page = Assert.Single(window.GetVisualDescendants().OfType<HomeView>());
            Assert.Same(model.Home, page.DataContext);
            Assert.Equal(window.RequestedThemeVariant, page.ActualThemeVariant);
            Assert.True(page.IsEffectivelyVisible);
            await MainWindowTests.Flush(window);
            using (var frame = ControlRendering.Render(window))
                Assert.NotEqual(0, frame.GetPixel(600, 200).Alpha);
            Assert.True(Text(page, "How it works").IsEffectivelyVisible);
            Assert.True(Text(page, model.Home.XPlaneTitle).IsEffectivelyVisible);
            Assert.True(Text(page, model.Home.QualityTitle).IsEffectivelyVisible);
            Assert.Equal("Look for a new version of OrthoStreamXP now", ToolTip.GetTip(ButtonFor(page, model.Home.CheckForUpdates)));
            Assert.Equal(model.Home.CheckForUpdatesText, AutomationProperties.GetName(ButtonFor(page, model.Home.CheckForUpdates)));
            var start = ButtonFor(page, model.Home.StartStop);
            Assert.True(start.IsEffectivelyEnabled);
            Assert.Equal("Start", AutomationProperties.GetName(start));
            var autoStart = Assert.Single(page.GetVisualDescendants().OfType<CheckBox>(), check => check.Content is "Start when OrthoStreamXP opens");
            autoStart.IsChecked = true;
            Assert.True(model.Preferences.AutoStart);
            Assert.True(WindowPreferences.Load(Path.Join(model.ProfileRoot, "window.json")).AutoStart);

            var status = page.FindControl<Border>("StatusDisc")!;
            MainWindowTests.AssertBrush(status, status.Background, "ControlStrongFillColorDefaultBrush");
            MainWindowTests.SetMountState(model, MountState.Starting);
            await MainWindowTests.Flush(window);
            Assert.False(start.IsEffectivelyEnabled);
            Assert.True(Assert.Single(page.GetVisualDescendants().OfType<ProgressBar>()).IsEffectivelyVisible);
            MainWindowTests.AssertBrush(status, status.Background, "SystemFillColorCautionBrush");
            MainWindowTests.SetMountState(model, MountState.Running);
            await MainWindowTests.Flush(window);
            Assert.Equal("Stop", AutomationProperties.GetName(start));
            Assert.True(Text(page, "This session").IsEffectivelyVisible);
            Assert.Equal(4, page.GetVisualDescendants().OfType<TextBlock>().Count(t => t.IsEffectivelyVisible && t.Classes.Contains("StatValue")));
            MainWindowTests.AssertBrush(status, status.Background, "AccentFillColorDefaultBrush");
            MainWindowTests.SetMountState(model, MountState.Stopped);
            SetProperty(model.Mount, nameof(model.Mount.Problem), new UserProblem("A test failure", "Read the log", ProblemAction.None));
            await MainWindowTests.Flush(window);
            Assert.Equal("OrthoStreamXP could not start", model.Home.StatusTitle);
            MainWindowTests.AssertBrush(status, status.Background, "SystemFillColorCriticalBrush");

            object argument = new();
            object? received = null;
            var action = new RelayCommand<object>(value => received = value);
            Notice[] notices =
            [
                new(Severity.Info, "An informational notice", "Details", "Open fixture", action, argument),
                new(Severity.Error, "An error notice", "Details"),
                new(Severity.Warning, "A warning notice", "Details"),
                new(Severity.Success, "A success notice", "Details"),
            ];
            SetProperty(model.Home, nameof(model.Home.Notices), notices);
            await MainWindowTests.Flush(window);
            var bars = page.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("NoticeBar")).ToArray();
            Assert.Equal(4, bars.Length);
            string[] backgrounds = ["Informational", "Error", "Warning", "Success"];
            string[] foregrounds = ["Attention", "Critical", "Caution", "Success"];
            for (int i = 0; i < bars.Length; i++)
            {
                Assert.True(bars[i].IsEffectivelyVisible);
                MainWindowTests.AssertBrush(bars[i], bars[i].Background, $"InfoBar{backgrounds[i]}SeverityBackgroundBrush");
                var glyph = Assert.Single(bars[i].GetVisualDescendants().OfType<TextBlock>(), t => t.Classes.Contains("NoticeGlyph"));
                Assert.Equal(notices[i].Glyph, glyph.Text);
                MainWindowTests.AssertBrush(glyph, glyph.Foreground, $"SystemFillColor{foregrounds[i]}Brush");
                Assert.Equal(i == 0, Assert.Single(bars[i].GetVisualDescendants().OfType<Button>()).IsEffectivelyVisible);
            }
            var noticeAction = ButtonFor(page, action);
            noticeAction.Focus();
            PressSpace(window);
            Assert.Same(argument, received);

            int switchAttempts = 0;
            var row = new PackageRow("Test package", "/fixture/Test package", true, (_, _) => ++switchAttempts != 1);
            SetProperty(model.Home, nameof(model.Home.Packages), new[] { row });
            await MainWindowTests.Flush(window);
            var mount = Assert.Single(page.GetVisualDescendants().OfType<CheckBox>(), check => AutomationProperties.GetName(check) == "Mount Test package");
            Assert.Equal("/fixture/Test package", Text(page, row.Where).Text);
            mount.BringIntoView();
            await MainWindowTests.Flush(window);
            Assert.True(mount.Focus());
            PressSpace(window);
            await MainWindowTests.Flush(window);
            Assert.Equal(1, switchAttempts);
            Assert.True(row.IsMounted);
            Assert.True(mount.IsChecked);
            PressSpace(window);
            await MainWindowTests.Flush(window);
            Assert.False(row.IsMounted);
            Assert.False(mount.IsChecked);
            var entry = Assert.Single(mount.GetVisualAncestors().OfType<Grid>(), g => g.Classes.Contains("PackageEntry"));
            Assert.Equal(0.6, entry.Opacity);

            SetProperty(model.Home, nameof(model.Home.Packages), new[] { new PackageRow(row.Name, row.Where, true, null) });
            await MainWindowTests.Flush(window);
            Assert.False(Assert.Single(page.GetVisualDescendants().OfType<CheckBox>(), check => AutomationProperties.GetName(check) == "Mount Test package").IsEffectivelyEnabled);
            ButtonFor(page, model.Home.ChangeQuality).Command!.Execute(null);
            await MainWindowTests.Flush(window);
            Assert.Same(model.Settings, model.CurrentPage);
            Assert.DoesNotContain(window.GetVisualDescendants(), visual => visual is HomeView);
            model.Show(model.Home);
            await MainWindowTests.Flush(window);
            Assert.Same(model.Home, Assert.Single(window.GetVisualDescendants().OfType<HomeView>()).DataContext);
        }));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Report_renders_bound_figures_charts_and_review_and_replaces_the_backdrop(bool dark) => fixture.Dispatch(async () =>
    {
        using var diagnostics = new PageDiagnostics();
        using var tree = new TempTree();
        using var model = new MainViewModel(new TestFolderPicker(), false, tree.Root);
        var page = new HomeView { DataContext = model.Home };
        var window = ControlRendering.Show(page, dark, 1200, 900);
        try
        {
            var reportPanel = page.FindControl<StackPanel>("ReportPanel")!;
            Assert.False(reportPanel.IsEffectivelyVisible);
            DateTime end = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            FlightReport Report(long standIns) => new(end.AddMinutes(-5), end, "level0",
            [
                new(0, 51, 0, 175, 0, 0, 0, 0, 0),
                new(120, 51.06, 0.1, 275, 40, 5_200_000, 5, standIns, 1000),
                new(240, 51.02, 0.2, 375, 60, 6_300_000, 16, standIns, 1000),
            ]);
            var report = Report(3);
            SetProperty(model.Home, nameof(model.Home.Report), report);
            var review = new FlightReview(0, end, 5, [new("download-workers", "Download workers", "128", "96", "Fixture reasoning")]);
            typeof(HomeViewModel).GetMethod("ShowReviewOf", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(model.Home, [review]);
            await MainWindowTests.Flush(window);
            Assert.True(reportPanel.IsEffectivelyVisible);
            var reviewPanel = page.FindControl<Border>("ReviewPanel")!;
            Assert.True(reviewPanel.IsEffectivelyVisible);
            Assert.True(ButtonFor(page, model.Home.ApplyReview).IsEffectivelyVisible);
            Assert.Equal("Fixture reasoning", Text(reviewPanel, "Fixture reasoning").Text);
            Assert.True(Text(reportPanel, model.Home.ReportTitle).IsEffectivelyVisible);

            var chart = Assert.Single(reportPanel.GetVisualDescendants().OfType<FlightChart>());
            var route = Assert.Single(reportPanel.GetVisualDescendants().OfType<RouteMap>());
            Assert.Same(report, chart.Report);
            Assert.Same(report, route.Report);
            Assert.Equal(170d, chart.Bounds.Height);
            Assert.Equal(new Size(300, 170), route.Bounds.Size);
            Assert.Null(route.Backdrop);
            Assert.True(Text(reportPanel, "Download speed (Mbit/s, left)").IsEffectivelyVisible);
            route.BringIntoView();
            await MainWindowTests.Flush(window);
            using (var routeFrame = ControlRendering.Render(route))
                Assert.True(routeFrame.Pixels.Distinct().Count() > 3);
            using (var chartFrame = ControlRendering.Render(chart))
                Assert.True(chartFrame.Pixels.Distinct().Count() > 3);

            string[] expected = [Icons.Airplane, Icons.Photo, Icons.Download, Icons.World];
            var figures = page.FindControl<ItemsControl>("ReportFigures")!;
            var grids = figures.GetVisualDescendants().OfType<Grid>().Where(grid => grid.Classes.Contains("ReportFigure")).ToArray();
            Assert.Equal(4, grids.Length);
            for (int i = 0; i < grids.Length; i++)
            {
                var glyph = Assert.Single(grids[i].GetVisualDescendants().OfType<TextBlock>(), t => t.Classes.Contains("Icon"));
                Assert.Equal(expected[i], glyph.Text);
                Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(glyph.FontFamily), out IGlyphTypeface? face));
                Assert.Equal("FluentSystemIcons-Regular", face!.FamilyName);
                Assert.NotEqual(0, face.GetGlyph((uint)Assert.Single(glyph.Text!.EnumerateRunes().ToArray()).Value));
            }
            await MainWindowTests.Flush(window);
            VerifyRating("Success", "Success", Icons.Completed);
            var backdrop = new WriteableBitmap(new PixelSize(600, 340), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            SetProperty(model.Home, nameof(model.Home.ReportBackdrop), backdrop);
            Assert.Same(backdrop, route.Backdrop);
            SetProperty(model.Home, nameof(model.Home.Report), Report(35));
            Assert.Null(route.Backdrop);
            await MainWindowTests.Flush(window);
            VerifyRating("Warning", "Caution", Icons.Warning);
            SetProperty(model.Home, nameof(model.Home.Report), Report(250));
            await MainWindowTests.Flush(window);
            VerifyRating("Error", "Critical", Icons.ErrorBadge);
            var figuresNow = figures.GetVisualDescendants().OfType<Grid>().Where(grid => grid.Classes.Contains("ReportFigure")).ToArray();
            var poor = Assert.Single(figuresNow, grid => grid.Classes.Contains("poor"));
            var poorValue = Assert.Single(poor.GetVisualDescendants().OfType<TextBlock>(), t => t.Classes.Contains("ReportValue"));
            MainWindowTests.AssertBrush(poorValue, poorValue.Foreground, "SystemFillColorCriticalBrush");

            MainWindowTests.SetMountState(model, MountState.Starting);
            Assert.False(reviewPanel.IsEffectivelyVisible);
            Assert.False(reportPanel.IsEffectivelyVisible);
            MainWindowTests.SetMountState(model, MountState.Stopped);
            Assert.Null(route.Report);
            Assert.False(reportPanel.IsEffectivelyVisible);

            void VerifyRating(string severity, string fill, string expectedGlyph)
            {
                var verdict = Assert.Single(page.GetVisualDescendants().OfType<Border>(), b => b.Name == "ReportVerdictBar");
                MainWindowTests.AssertBrush(verdict, verdict.Background, $"InfoBar{severity}SeverityBackgroundBrush");
                var glyph = Assert.Single(verdict.GetVisualDescendants().OfType<TextBlock>(), t => t.Classes.Contains("VerdictGlyph"));
                Assert.Equal(expectedGlyph, glyph.Text);
                MainWindowTests.AssertBrush(glyph, glyph.Foreground, $"SystemFillColor{fill}Brush");
            }
        }
        finally
        {
            window.Close();
            await model.StopBackgroundWorkAsync();
        }
    });

    private static TextBlock Text(Control control, string text) =>
        Assert.Single(control.GetVisualDescendants().OfType<TextBlock>(), part => part.Text == text);

    private static Button ButtonFor(Control control, System.Windows.Input.ICommand command) =>
        Assert.Single(control.GetVisualDescendants().OfType<Button>(), button => button.Command == command);

    internal static void SetProperty(object target, string name, object? value) =>
        target.GetType().GetProperty(name)!.SetValue(target, value);

    internal static void PressSpace(TopLevel top)
    {
        top.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        top.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    }
}
