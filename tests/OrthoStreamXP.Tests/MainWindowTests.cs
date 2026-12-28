using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Logging;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OrthoStreamXP.Gui;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class MainWindowTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Sidebar_realizes_the_navigation_and_selection_chrome(bool dark) => fixture.Dispatch(async () =>
    {
        await WithShell(dark, async (window, model, surface) =>
        {
            var list = window.FindControl<ListBox>("NavigationList")!;
            Assert.Equal(new Size(820, 560), new Size(window.MinWidth, window.MinHeight));
            Assert.Equal(new Size(1080, 740), new Size(window.Width, window.Height));
            Assert.Equal(WindowStartupLocation.CenterScreen, window.WindowStartupLocation);
            Assert.Equal(["Home", "Settings", "Cache", "Packages", "X-Plane Custom Scenery",
                "Airports", "Add-ons", "Log", "About"], model.Navigation.Select(item => item.Title));
            var airports = RealizedRow(model.Airports);
            var addons = RealizedRow(model.Addons);
            Assert.Contains(airports.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == Icons.Airplane);
            Assert.Contains(addons.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == Icons.Puzzle);
            var quiet = Assert.Single(airports.GetVisualDescendants().OfType<Ellipse>(), ellipse => ellipse.Name == "News");
            Assert.False(quiet.IsEffectivelyVisible);
            var dot = Assert.Single(addons.GetVisualDescendants().OfType<Ellipse>(), ellipse => ellipse.Name == "News");
            Assert.False(dot.IsEffectivelyVisible);
            var news = Assert.IsType<NavItem>(addons.DataContext);
            news.HasNews = true;
            await Flush(window);
            Assert.False(quiet.IsEffectivelyVisible);
            Assert.True(dot.IsEffectivelyVisible);
            Assert.Equal(new Size(8, 8), dot.Bounds.Size);
            Assert.Equal("Add-ons, something new", news.SpokenTitle);
            Assert.Equal(news.SpokenTitle, AutomationProperties.GetName(addons));
            news.HasNews = false;
            Assert.False(dot.IsEffectivelyVisible);
            Assert.Equal("Add-ons", news.SpokenTitle);
            Assert.Equal(news.SpokenTitle, AutomationProperties.GetName(addons));

            int changes = 0;
            model.PropertyChanged += (_, e) => changes += e.PropertyName == nameof(model.CurrentPage) ? 1 : 0;
            var log = model.Navigation.Single(item => item.Page == model.LogPage);
            list.SelectedItem = log;
            await Flush(window);
            Assert.Same(log, model.SelectedNav);
            Assert.Same(model.LogPage, model.CurrentPage);
            Assert.Equal(1, changes);
            var pill = Assert.Single(RealizedRow(model.LogPage).GetVisualDescendants().OfType<Rectangle>(), part => part.Name == "Pill");
            Assert.True(pill.IsEffectivelyVisible);
            Assert.Equal(new Size(3, 16), pill.Bounds.Size);
            AssertBrush(window, pill.Fill, "AccentFillColorDefaultBrush");

            var state = Assert.Single(window.GetVisualDescendants().OfType<Ellipse>(), part => part.Classes.Contains("MountState"));
            SetMountState(model, MountState.Starting);
            AssertBrush(window, state.Fill, "SystemFillColorCautionBrush");
            SetMountState(model, MountState.Running);
            AssertBrush(window, state.Fill, "SystemFillColorSuccessBrush");
            SetMountState(model, MountState.Stopping);
            AssertBrush(window, state.Fill, "SystemFillColorCautionBrush");
            SetMountState(model, MountState.Stopped);
            AssertBrush(window, state.Fill, "ControlStrongFillColorDefaultBrush");
            var theme = Assert.Single(window.GetVisualDescendants().OfType<Button>(), button => button.Command == model.ChangeTheme);
            Assert.NotNull(ToolTip.GetTip(theme));
            ThemeVariant? previous = Application.Current!.RequestedThemeVariant;
            try
            {
                var labels = new HashSet<string?>();
                for (int i = 0; i < 3; i++)
                {
                    labels.Add(AutomationProperties.GetName(theme));
                    Assert.Contains(theme.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == model.Theme.Glyph);
                    model.ChangeTheme.Execute(null);
                }
                Assert.Equal(3, labels.Count);
                Assert.Contains("System theme", labels);
                Assert.Contains("Light theme", labels);
                Assert.Contains("Dark theme", labels);
            }
            finally { Application.Current.RequestedThemeVariant = previous; }

            ListBoxItem RealizedRow(IPage page) =>
                Assert.IsType<ListBoxItem>(list.ContainerFromItem(model.Navigation.Single(item => item.Page == page)));
        });
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Close_honors_external_cancellation_and_coalesces_owned_build_and_mount_prompts(bool dark) => fixture.Dispatch(() =>
        WithShell(dark, async (window, model, surface) =>
        {
            EventHandler<WindowClosingEventArgs> cancelClose = (_, e) => e.Cancel = true;
            window.Closing += cancelClose;
            window.Close();
            await Flush(window);
            Assert.True(window.IsVisible);
            Assert.False(window.Committed);
            window.Closing -= cancelClose;

            model.RunSetup();
            var builder = model.Setup!.Builder;
            var buildDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            typeof(BuildSceneryViewModel).GetProperty(nameof(builder.IsBuilding))!.SetValue(builder, true);
            typeof(BuildSceneryViewModel).GetField("_buildTask", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(builder, buildDone.Task);
            SetMountState(model, MountState.Running);
            try
            {
                window.Hide();
                window.RequestClose();
                window.RequestClose();
                await Flush(window);
                var build = Assert.IsType<MessageDialog>(Assert.Single(window.OwnedWindows));
                Assert.Same(window, build.Owner);
                Assert.True(window.IsVisible);
                Assert.True(build.FindControl<Button>("CancelButton")!.IsDefault);
                Assert.Contains("tiles already built are kept", Assert.IsType<MessageDialogModel>(build.DataContext).Message, StringComparison.Ordinal);
                window.Close();
                Assert.Same(build, Assert.Single(window.OwnedWindows));
                build.Close(false);
                await Flush(window);
                Assert.Empty(window.OwnedWindows);
                Assert.False(window.Committed);
                Assert.True(builder.IsBuilding);

                window.RequestClose();
                await Flush(window);
                Assert.IsType<MessageDialog>(Assert.Single(window.OwnedWindows)).Close(true);
                await Flush(window);
                Assert.Empty(window.OwnedWindows);
                Assert.False(window.Committed);
                typeof(BuildSceneryViewModel).GetProperty(nameof(builder.IsBuilding))!.SetValue(builder, false);
                buildDone.SetResult();
                await Flush(window);
                var mount = Assert.IsType<MessageDialog>(Assert.Single(window.OwnedWindows));
                Assert.Contains("loses the photo scenery", Assert.IsType<MessageDialogModel>(mount.DataContext).Message, StringComparison.Ordinal);
                window.RequestClose();
                Assert.Same(mount, Assert.Single(window.OwnedWindows));
                mount.Close(false);
                await Flush(window);
                Assert.False(window.Committed);
                Assert.False(model.Mount.StartsBlocked);
            }
            finally
            {
                typeof(BuildSceneryViewModel).GetProperty(nameof(builder.IsBuilding))!.SetValue(builder, false);
                buildDone.TrySetResult();
                SetMountState(model, MountState.Stopped);
                model.CloseSetup();
            }
        }));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Handover_rechecks_the_simulator_and_loses_to_quit_or_restore(bool dark) => fixture.Dispatch(async () =>
    {
        bool? running = true;
        var focus = new Queue<TaskCompletionSource<bool>>();
        await WithShell(dark, async (window, model, surface) =>
        {
            model.Show(model.LogPage);
            Task quitDuringHandover = window.HandOverAsync();
            window.RestoreAfterSimulatorExit();
            focus.Dequeue().SetResult(true);
            await quitDuringHandover;
            Assert.True(window.IsVisible);
            Assert.Same(model.LogPage, model.CurrentPage);

            Task unknownProcess = window.HandOverAsync();
            running = null;
            focus.Dequeue().SetResult(true);
            await unknownProcess;
            Assert.True(window.IsVisible);
            running = true;

            Task superseded = window.HandOverAsync();
            Task restored = window.HandOverAsync();
            focus.Dequeue().SetResult(true);
            await superseded;
            Assert.True(window.IsVisible);
            window.Restore();
            focus.Dequeue().SetResult(true);
            await restored;
            Assert.True(window.IsVisible);

            Task current = window.HandOverAsync();
            focus.Dequeue().SetResult(true);
            await current;
            Assert.False(window.IsVisible);
            Assert.True(surface.Visible);
            window.RestoreAfterSimulatorExit();
            Assert.True(window.IsVisible);
            Assert.False(surface.Visible);
            Assert.Same(model.Home, model.CurrentPage);
        }, (settle, timeout, token) =>
        {
            Assert.Equal(TimeSpan.FromSeconds(1), settle);
            Assert.Equal(TimeSpan.FromMinutes(3), timeout);
            Assert.True(token.CanBeCanceled);
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            focus.Enqueue(completion);
            return completion.Task;
        }, () => running);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Update_offers_serialize_and_confirmation_rechecks_the_release(bool dark) => fixture.Dispatch(() =>
        WithShell(dark, async (window, model, surface) =>
        {
            var settings = SettingsDocument.Load(model.SettingsPath);
            settings.Set("xplane", model.ProfileRoot);
            settings.Save();
            var page = model.Addons;
            var first = Card("first");
            var second = Card("second");
            await page.InstallOrOfferAsync(first);
            await page.InstallOrOfferAsync(second);
            await Flush(window);
            var dialog = Assert.IsType<UpdateDialog>(Assert.Single(window.OwnedWindows));
            Assert.Contains("first", Assert.IsType<UpdateOffer>(dialog.DataContext).Heading, StringComparison.Ordinal);
            dialog.Close(false);
            await Flush(window);
            dialog = Assert.IsType<UpdateDialog>(Assert.Single(window.OwnedWindows));
            Assert.Contains("second", Assert.IsType<UpdateOffer>(dialog.DataContext).Heading, StringComparison.Ordinal);
            second.Release = second.Release! with { Version = "v3" };
            dialog.Close(true);
            await Flush(window);
            Assert.Empty(window.OwnedWindows);
            Assert.False(second.Busy);
            Assert.Null(second.Error);

            Task report = window.ReportAsync("Update checked", Severity.Info);
            var information = Assert.IsType<MessageDialog>(Assert.Single(window.OwnedWindows));
            Assert.True(information.FindControl<Button>("AcceptButton")!.IsDefault);
            Assert.Equal("Update checked", Assert.IsType<MessageDialogModel>(information.DataContext).Message);
            information.Close(true);
            await report;

            AddonCard Card(string id)
            {
                var card = new AddonCard(page, new Addon(id, AddonKind.Plugin, id, "", $"owner/{id}", id, null, null))
                {
                    Release = new AddonRelease("v2", new MeshAsset("fixture.zip", "https://example.test/fixture.zip", 1)),
                };
                card.SetPlaces([new AddonPlace(model.ProfileRoot, new InstalledAddon("v1"))]);
                page.Plugins.Add(card);
                return card;
            }
        }));

    internal static async Task WithShell(bool dark, Func<MainWindow, MainViewModel, ShellTraySurface, Task> test,
        Func<TimeSpan, TimeSpan, CancellationToken, Task<bool>>? handOver = null, Func<bool?>? running = null)
    {
        using var diagnostics = new PageDiagnostics();
        using var tree = new TempTree();
        using var model = new MainViewModel(new TestFolderPicker(), false, tree.Root);
        var surface = new ShellTraySurface();
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        MainWindow window = null!;
        int commits = 0;
        using (window = new MainWindow(model, () =>
        {
            commits++;
            window.Close();
            finished.TrySetResult();
        }, _ => surface, handOver, running))
        {
            window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
            window.Show();
            try
            {
                await Flush(window);
                Assert.Equal(window.RequestedThemeVariant, window.ActualThemeVariant);
                await test(window, model, surface);
            }
            finally
            {
                window.CloseDialog();
                await Flush(window);
                window.RequestClose();
                await finished.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
                await model.StopBackgroundWorkAsync();
            }
            Assert.True(window.Committed);
            Assert.Equal(1, commits);
            Assert.False(window.IsVisible);
        }
    }

    internal static async Task Flush(Window window)
    {
        window.UpdateLayout();
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
    }

    internal static void AssertBrush(Control control, IBrush? actual, string resource)
    {
        Assert.True(control.TryFindResource(resource, control.ActualThemeVariant, out object? expected));
        Assert.Same(expected, actual);
    }

    internal static void SetMountState(MainViewModel model, MountState state) =>
        typeof(MountController).GetProperty(nameof(model.Mount.State))!.SetValue(model.Mount, state);

    internal sealed class ShellTraySurface : ITraySurface
    {
        public bool Visible { get; set; }
        public event EventHandler? Open { add { } remove { } }
        public event EventHandler? Exit { add { } remove { } }
        public void Dispose() { }
    }
}

internal sealed class PageDiagnostics : ILogSink, IDisposable
{
    private readonly ILogSink? _previous = Logger.Sink;
    private readonly Func<Action, bool>? _previousCommandDispatch = ObservedCommand.PostToUi;
    private readonly List<string> _issues = [];

    public PageDiagnostics()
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
        Logger.Sink = _previous;
        ObservedCommand.PostToUi = _previousCommandDispatch;
        Assert.True(_issues.Count == 0, string.Join(Environment.NewLine, _issues));
    }
}
