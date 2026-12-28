using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Logging;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OrthoStreamXP.Gui;
using OrthoStreamXP.Setup;
using OrthoStreamXP.Textures;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class SettingsViewTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Tabs_bind_editors_preserve_presets_and_handle_folder_conflicts(bool dark) => fixture.Dispatch(async () =>
    {
        using var tree = new TempTree();
        var picker = new TestFolderPicker();
        using var main = CreateMain(tree, picker);
        using var diagnostics = new BatchBViewDiagnostics();
        var model = main.Settings;
        var page = new SettingsView { DataContext = model };
        var window = ControlRendering.Show(page, dark, 1200, 900);
        try
        {
            var tabs = page.FindControl<TabControl>("Tabs")!;
            Assert.Equal(new[] { "Quality", "Folders", "Pictures and download", "Colours", "Night", "Tuning", "Other" },
                tabs.Items.Cast<TabItem>().Select(item => item.Header));
            var radios = page.GetVisualDescendants().OfType<RadioButton>().ToArray();
            Assert.Equal(model.Presets.Count, radios.Length);
            var current = Assert.Single(radios, r => r.IsChecked == true);
            var alternate = radios.First(r => r != current);
            var alternateOption = Assert.IsType<PresetOption>(alternate.DataContext);
            var resolution = Named<ComboBox>(alternate, $"{alternateOption.Title} resolution");
            resolution.SelectedItem = TextureResolution.Medium;
            Assert.Equal(TextureResolution.Medium, alternateOption.Resolution);
            Assert.True(current.IsChecked);
            BatchBViewDiagnostics.Click(window, alternate, new Point(30, 24));
            Assert.True(alternate.IsChecked);
            Assert.False(current.IsChecked);
            Assert.Equal(TextureResolution.Medium, alternateOption.Resolution);
            Assert.True(Text(page, alternateOption.BestFor).IsEffectivelyVisible);
            Assert.Contains(page.GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("Badge") && b.IsEffectivelyVisible);

            SetTab(window, tabs, 1);
            Assert.Equal(1, model.Tab);
            var folderEditor = Named<TextBox>(page, "X-Plane folder");
            var browse = CommandButton(page, model.BrowseXPlane);
            var invalid = Text(page, model.XPlaneStatus);
            Assert.Contains("invalid", invalid.Classes);
            Assert.Same(invalid.FindResource(window.ActualThemeVariant, "SystemFillColorCriticalBrush"), invalid.Foreground);
            Task choice = Assert.IsType<AsyncRelayCommand>(browse.Command).ExecuteAsync();
            string valid = tree.PathOf("simulator");
            Directory.CreateDirectory(Path.Join(valid, "Custom Scenery"));
            folderEditor.Focus();
            folderEditor.Text = valid;
            Assert.Empty(model.XPlaneFolder);
            Assert.True(Named<TextBox>(page, "Scenery packages folder").Focus());
            Assert.Equal(valid, model.XPlaneFolder);
            string conflicting = Directory.CreateDirectory(tree.PathOf("stale simulator selection")).FullName;
            picker.Result.SetResult(conflicting);
            await choice.ConfigureAwait(true);
            Assert.Equal(valid, model.XPlaneFolder);
            Assert.DoesNotContain("invalid", Text(page, model.XPlaneStatus).Classes);
            var cacheStatus = page.GetVisualDescendants().OfType<TextBlock>().Last(text => text.Classes.Contains("StatusLine"));
            Assert.True(cacheStatus.IsEffectivelyVisible);
            Assert.False(string.IsNullOrEmpty(cacheStatus.Text));

            SetTab(window, tabs, 2);
            Assert.Equal(2, model.Tab);
            Named<ComboBox>(page, "Where the pictures come from").SelectedItem = model.Providers[2];
            Assert.Same(model.Providers[2], model.Provider);
            Assert.Same(model.ConnectionTest.Run, Named<Button>(page, "Test my connection").Command);
            Assert.True(Named<Button>(page, "Test my connection").IsEffectivelyEnabled);
            var downloads = Named<Slider>(page, "Downloads at once");
            downloads.Value = 128;
            await BatchBViewDiagnostics.Until(() => model.DownloadWorkers == 128).ConfigureAwait(true);
            Assert.True(Text(page, "128 at once").IsEffectivelyVisible);

            SetTab(window, tabs, 4);
            foreach (string name in new[] { "Light the towns at night", "Skip the photos at night" })
            {
                var check = Named<CheckBox>(page, name);
                bool initial = check.IsChecked == true;
                BatchBViewDiagnostics.Click(window, check);
                Assert.Equal(!initial, check.IsChecked);
                Assert.Equal(!initial ? "On" : "Off", check.Content);
            }
            Assert.Equal(Named<CheckBox>(page, "Light the towns at night").IsChecked, model.NightLightsOn);
            Assert.Equal(Named<CheckBox>(page, "Skip the photos at night").IsChecked, model.SkipPhotosAtNight);

            SetTab(window, tabs, 5);
            Assert.True(Text(page, model.TuningText).IsEffectivelyVisible);
            BatchBViewDiagnostics.Click(window, CommandButton(page, model.AskReset));
            BatchBViewDiagnostics.Flush(window);
            Assert.True(Text(page, model.ResetQuestion).IsEffectivelyVisible);
            BatchBViewDiagnostics.Click(window, CommandButton(page, model.CancelReset));
            Assert.False(model.ConfirmingReset);
            BatchBViewDiagnostics.Flush(window);
            BatchBViewDiagnostics.Click(window, CommandButton(page, model.AskReset));
            BatchBViewDiagnostics.Flush(window);
            BatchBViewDiagnostics.Click(window, CommandButton(page, model.Reset));
            Assert.False(model.ConfirmingReset);
            Assert.False(CommandButton(page, model.AskReset).Command!.CanExecute(null));

            SetTab(window, tabs, 6);
            var address = Named<TextBox>(page, "X-Plane address");
            Assert.Equal("127.0.0.1:49000", ToolTip.GetTip(address));
            Assert.True(address.Focus());
            address.Text = "invalid address";
            Assert.True(Named<TextBox>(page, "X-Plane start options").Focus());
            Assert.True(Text(page, "Enter an IP address and port, such as 127.0.0.1:49000").IsEffectivelyVisible);
            Assert.Null(SettingsDocument.Load(model.FilePath).Get("xplane-address"));
            Assert.True(address.Focus());
            address.Text = "127.0.0.1:49000";
            Assert.True(CommandButton(page, model.OpenFile).Focus());
            Assert.Equal("127.0.0.1:49000", SettingsDocument.Load(model.FilePath).Get("xplane-address"));
            Assert.True(CommandButton(page, model.RunSetup).IsEffectivelyEnabled);
            Assert.True(Text(page, model.FilePath).IsEffectivelyVisible);
            using var frame = ControlRendering.Render(page);
            Assert.True(ControlRendering.Count(frame, new PixelRect(0, 0, frame.Width, frame.Height), c => c.Alpha > 0) > 1000);
        }
        finally
        {
            window.Close();
            await main.StopBackgroundWorkAsync().ConfigureAwait(true);
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Preview_pins_with_live_theme_and_delayed_sliders_follow_input(bool dark) => fixture.Dispatch(async () =>
    {
        using var tree = new TempTree();
        tree.WriteBytes("cache/level0_4096-4096/P/textures/21840_35872_BI16.dds",
            Dds.Encode(Images.SyntheticTile(3, 4, 14), 256, 256, 1, out _, out _));
        tree.WriteBytes("cache/level0_4096-4096/P/textures/22208_35296_BI16.dds",
            Dds.Encode(Images.SyntheticTile(4, 4, 14), 256, 256, 1, out _, out _));
        using var main = CreateMain(tree);
        using var diagnostics = new BatchBViewDiagnostics();
        var model = main.Settings;
        var page = new SettingsView { DataContext = model };
        var window = ControlRendering.Show(page, dark, 1000, 520);
        try
        {
            var tabs = page.FindControl<TabControl>("Tabs")!;
            SetTab(window, tabs, SettingsViewModel.ColoursTab);
            await BatchBViewDiagnostics.Until(() => model.ColourPreview.HasPicture).ConfigureAwait(true);
            BatchBViewDiagnostics.Flush(window);
            var pin = page.FindControl<Border>("PreviewPin")!;
            var layer = page.FindControl<Border>("PreviewPinLayer")!;
            var scroller = page.FindControl<ScrollViewer>("Scroller")!;
            var viewport = scroller.GetVisualDescendants().OfType<ScrollContentPresenter>()
                .Single(p => ReferenceEquals(p.TemplatedParent, scroller));
            var before = Named<Image>(page, "The photo as downloaded");
            var after = Named<Image>(page, "The photo with the colour settings");
            Assert.Same(model.ColourPreview.Before, before.Source);
            Assert.Same(model.ColourPreview.After, after.Source);
            Assert.Equal(before.Bounds.Size, after.Bounds.Size);
            Assert.Null(pin.Background);
            Assert.Null(layer.Background);
            double threshold = pin.TranslatePoint(default, viewport)!.Value.Y;
            Assert.True(threshold > 0);
            scroller.Offset = new Vector(0, threshold + 32);
            BatchBViewDiagnostics.Flush(window);
            Assert.InRange(pin.TranslatePoint(default, viewport)!.Value.Y, -1, 1);
            Assert.Same(pin.FindResource(window.ActualThemeVariant, "SolidBackgroundFillColorBaseBrush"), pin.Background);
            Assert.Same(layer.FindResource(window.ActualThemeVariant, "LayerFillColorDefaultBrush"), layer.Background);
            var previousColor = Assert.IsAssignableFrom<ISolidColorBrush>(pin.Background).Color;
            window.RequestedThemeVariant = dark ? ThemeVariant.Light : ThemeVariant.Dark;
            BatchBViewDiagnostics.Flush(window);
            Assert.NotEqual(previousColor, Assert.IsAssignableFrom<ISolidColorBrush>(pin.Background).Color);
            scroller.Offset = default;
            BatchBViewDiagnostics.Flush(window);
            Assert.Null(pin.Background);

            var next = CommandButton(page, model.ColourPreview.NextPhoto);
            var previousBefore = before.Source;
            var previousAfter = after.Source;
            string previousPlace = model.ColourPreview.Place;
            BatchBViewDiagnostics.Click(window, next);
            await BatchBViewDiagnostics.Until(() => model.ColourPreview.Place != previousPlace).ConfigureAwait(true);
            Assert.NotSame(previousBefore, before.Source);
            Assert.NotSame(previousAfter, after.Source);

            var seasons = Named<CheckBox>(page, "Colour the scenery for the season");
            model.SeasonsOn = false;
            var strength = Named<Slider>(page, "Season strength");
            Assert.False(strength.IsEffectivelyEnabled);
            Assert.Equal(0.4, strength.Opacity);
            seasons.IsChecked = true;
            Named<ComboBox>(page, "Season").SelectedItem = model.SeasonChoices[^1];
            Assert.Same(model.SeasonChoices[^1], model.Season);
            Assert.True(strength.IsEffectivelyEnabled);
            strength.Value = 60;
            await BatchBViewDiagnostics.Until(() => model.SeasonStrength == 60).ConfigureAwait(true);
            Assert.True(Text(page, "60 %").IsEffectivelyVisible);

            var exposure = Named<Slider>(page, "Exposure");
            exposure.Value = 75;
            await BatchBViewDiagnostics.Until(() => model.ColourPreview.Notes.Contains("Exposure 75 %", StringComparison.Ordinal))
                .ConfigureAwait(true);

            scroller.Offset = new Vector(0, threshold + 32);
            BatchBViewDiagnostics.Flush(window);
            SetTab(window, tabs, 0);
            Assert.Null(pin.Background);
            Assert.Equal(0, Assert.IsType<TranslateTransform>(pin.RenderTransform).Y);
            window.Height = 900;
            BatchBViewDiagnostics.Flush(window);
            var ground = Named<Slider>(page, "Ground detail");
            ground.BringIntoView();
            BatchBViewDiagnostics.Flush(window);
            BatchBViewDiagnostics.Click(window, ground, new Point(ground.Bounds.Width * 0.5, ground.Bounds.Height * 0.5));
            Assert.Equal(30, model.GroundDetail);
            await BatchBViewDiagnostics.Until(() => model.GroundDetail > 30).ConfigureAwait(true);
            double setByPointer = model.GroundDetail;
            Assert.Equal(0, setByPointer % 10);
            Assert.True(ground.Focus());
            window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.None, "");
            window.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.None, "");
            await BatchBViewDiagnostics.Until(() => model.GroundDetail == setByPointer + 10).ConfigureAwait(true);

            using var replacementTree = new TempTree();
            using var replacement = CreateMain(replacementTree);
            ground.Value = 100;
            page.DataContext = replacement.Settings;
            await BatchBViewDiagnostics.Until(() => !replacement.Settings.ShowToast && !model.ShowToast).ConfigureAwait(true);
            Assert.Equal(setByPointer + 10, model.GroundDetail);
            Assert.Equal(30, replacement.Settings.GroundDetail);

            page.DataContext = model;
            SetTab(window, tabs, SettingsViewModel.ColoursTab);
            model.CacheFolder = "";
            Assert.Null(before.Source);
            Assert.Null(after.Source);
            Assert.False(model.ColourPreview.HasPicture);
            BatchBViewDiagnostics.SetMountState(main.Mount, MountState.Running);
            BatchBViewDiagnostics.Flush(window);
            Assert.True(Text(page, model.LockedText).IsEffectivelyVisible);
            Assert.True(next.IsEffectivelyVisible);
            Assert.True(CommandButton(page, model.StopStreaming).IsEffectivelyEnabled);
            Assert.False(Named<Slider>(page, "Exposure").IsEffectivelyEnabled);
            SetTab(window, tabs, 4);
            Assert.False(Named<CheckBox>(page, "Light the towns at night").IsEffectivelyEnabled);
            Assert.False(Named<CheckBox>(page, "Skip the photos at night").IsEffectivelyEnabled);
        }
        finally
        {
            BatchBViewDiagnostics.SetMountState(main.Mount, MountState.Stopped);
            window.Close();
            await main.StopBackgroundWorkAsync().ConfigureAwait(true);
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Toast_stays_out_of_hit_testing_resumes_during_fade_and_clears_on_detach(bool dark) => fixture.Dispatch(async () =>
    {
        using var tree = new TempTree();
        using var main = CreateMain(tree);
        using var diagnostics = new BatchBViewDiagnostics();
        var page = new SettingsView { DataContext = main.Settings };
        var window = ControlRendering.Show(page, dark, 820, 560);
        try
        {
            var toast = page.FindControl<Border>("Toast")!;
            Assert.False(toast.IsVisible);
            main.Settings.Exposure = 80;
            Assert.True(toast.IsVisible);
            Assert.False(toast.IsHitTestVisible);
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(toast));
            Assert.Equal("Saved", AutomationProperties.GetName(toast));
            await BatchBViewDiagnostics.Until(() => !main.Settings.ShowToast).ConfigureAwait(true);
            Assert.True(toast.IsVisible);
            main.Settings.Exposure = 75;
            Assert.True(toast.IsVisible);
            await BatchBViewDiagnostics.Until(() => !main.Settings.ShowToast).ConfigureAwait(true);
            Assert.True(toast.IsVisible);
            await BatchBViewDiagnostics.Until(() => !toast.IsVisible).ConfigureAwait(true);
            main.Settings.Exposure = 65;
            window.Content = null;
            Assert.False(toast.IsVisible);
            window.Content = page;
            BatchBViewDiagnostics.Flush(window);
            Assert.True(toast.IsVisible);
        }
        finally
        {
            window.Close();
            await main.StopBackgroundWorkAsync().ConfigureAwait(true);
        }
    });

    private static MainViewModel CreateMain(TempTree tree, TestFolderPicker? picker = null)
    {
        tree.WriteText(SettingsOptions.DefaultSettingsFile, $"""
            cache = {tree.PathOf("cache")}
            download-workers = 64
            level-change = 0
            ground-detail = 30
            """);
        return new MainViewModel(picker ?? new TestFolderPicker(), startBackgroundWork: false, profileRoot: tree.Root);
    }

    private static void SetTab(Window window, TabControl tabs, int index)
    {
        tabs.SelectedIndex = index;
        BatchBViewDiagnostics.Flush(window);
    }

    private static T Named<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => AutomationProperties.GetName(c) == name && c.IsEffectivelyVisible);

    private static TextBlock Text(Control root, string text) =>
        root.GetVisualDescendants().OfType<TextBlock>().First(c => c.Text == text);

    private static Button CommandButton(Control root, System.Windows.Input.ICommand command) =>
        root.GetVisualDescendants().OfType<Button>().Single(b => ReferenceEquals(b.Command, command));

}

internal sealed class BatchBViewDiagnostics : ILogSink, IDisposable
{
    private readonly ILogSink? _previous = Logger.Sink;
    private readonly Func<Action, bool>? _previousCommandDispatch = ObservedCommand.PostToUi;
    private readonly Action<Exception>? _previousReport = UiWork.ReportError;
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _issues = new();

    public BatchBViewDiagnostics()
    {
        Logger.Sink = this;
        UiWork.ReportError = error => _issues.Enqueue(error.ToString());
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
        if (IsEnabled(level, area)) _issues.Enqueue($"{area}: {messageTemplate} [{string.Join(", ", propertyValues)}]");
    }

    public void Dispose()
    {
        Logger.Sink = _previous;
        UiWork.ReportError = _previousReport;
        ObservedCommand.PostToUi = _previousCommandDispatch;
        Assert.Empty(_issues);
    }

    internal static async Task Until(Func<bool> ready)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        while (!ready())
        {
            timeout.Token.ThrowIfCancellationRequested();
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background, timeout.Token);
        }
    }

    internal static void Flush(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    internal static void Click(TopLevel root, Control control, Point? local = null)
    {
        Point point = control.TranslatePoint(local ?? new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
    }

    // Supply mount states without invoking a platform driver in headless UI tests.
    internal static void SetMountState(MountController mount, MountState state) =>
        typeof(MountController).GetProperty(nameof(MountController.State))!.SetValue(mount, state);
}
