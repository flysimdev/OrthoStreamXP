using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OrthoStreamXP.Gui;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class AirportsViewTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Search_flatten_and_undo_use_the_real_airport_controls(bool dark) => fixture.Dispatch(async () =>
    {
        using var tree = new TempTree();
        using var mount = new MountController(tree.PathOf("settings.ini"));
        const string source = """
            I
            1200 Version

            1 145 0 0 EBBR Brussels National
            1302 city Brussels
            1302 country BEL
            100 45.00 35 727 0.00 1 3 0 07R 50.8890356 4.4803936 126 0 6 0 0 2 25L 50.8989489 4.5233233 0 0 6 2 1 2

            17 5269 0 0 LSEZ Zermatt Heliport
            1302 flatten 1

            99
            """;
        string apt = tree.WriteText("Global Scenery/Global Airports/Earth nav data/apt.dat", source);
        string packs = tree.WriteText("Custom Scenery/scenery_packs.ini", "I\n1000 Version\nSCENERY\n\nSCENERY_PACK *GLOBAL_AIRPORTS*\n");
        string flattened = tree.PathOf($"Custom Scenery/{FlattenedAirports.PackageName}/Earth nav data/apt.dat");
        var model = new AirportsViewModel(mount, () => tree.Root);
        var page = new AirportsView { DataContext = model };
        var window = ControlRendering.Show(page, dark, 1000, 720);
        Func<Action, bool>? originalDispatch = ObservedCommand.PostToUi;
        ObservedCommand.PostToUi = action => { Dispatcher.UIThread.Post(action); return true; };
        try
        {
            model.OnShown();
            await Until(() => !model.Loading).ConfigureAwait(true);
            Assert.True(Text(page, "Search for an airport by its ICAO code, name or city.").IsEffectivelyVisible);
            var search = page.FindControl<TextBox>("SearchBox")!;
            Assert.Equal("ICAO code, name or city", search.Watermark);
            Assert.True(search.Focus());
            window.KeyTextInput("LSEZ");
            search.SelectAll();
            window.KeyTextInput("Brussels");
            Assert.Equal("", model.Search);
            await Until(() => model.Search == "Brussels").ConfigureAwait(true);
            window.UpdateLayout();
            var row = Assert.Single(model.Rows);
            Assert.True(Text(page, "EBBR").IsEffectivelyVisible);
            Assert.True(Text(page, "Brussels National").IsEffectivelyVisible);
            Assert.True(Text(page, "Brussels, BEL · from Global Airports").IsEffectivelyVisible);
            var flatten = ButtonNamed(page, "Flatten EBBR");
            var undo = ButtonNamed(page, "Undo the flattening of EBBR");
            Assert.True(flatten.IsEffectivelyEnabled);
            Assert.False(undo.IsEffectivelyVisible);

            Task change = Assert.IsType<AsyncRelayCommand>(flatten.Command).ExecuteAsync();
            Assert.True(row.Busy);
            Assert.True(Text(page, "Working…").IsEffectivelyVisible);
            await change.WaitAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
            window.UpdateLayout();
            Assert.False(row.Busy);
            Assert.False(flatten.IsEffectivelyVisible);
            Assert.True(undo.IsEffectivelyVisible);
            var state = Text(page, "Flattened by OrthoStreamXP");
            Assert.True(state.IsEffectivelyVisible);
            Assert.True(page.TryFindResource("SystemFillColorSuccessBrush", window.ActualThemeVariant, out object? success));
            Assert.Equal(((ISolidColorBrush)success!).Color, ((ISolidColorBrush)state.Foreground!).Color);
            Assert.Contains("1302 flatten 1", File.ReadAllText(flattened), StringComparison.Ordinal);
            Assert.Contains(FlattenedAirports.PackageName, File.ReadAllText(packs), StringComparison.Ordinal);
            Assert.Equal(source, File.ReadAllText(apt));

            await Assert.IsType<AsyncRelayCommand>(undo.Command).ExecuteAsync()
                .WaitAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
            window.UpdateLayout();
            Assert.True(flatten.IsEffectivelyVisible);
            Assert.False(undo.IsEffectivelyVisible);
            Assert.False(File.Exists(flattened));
            Assert.Equal(source, File.ReadAllText(apt));

            row.Error = "EBBR could not be flattened";
            Assert.True(Text(page, row.Error).IsEffectivelyVisible);
            model.Search = "no matches";
            window.UpdateLayout();
            Assert.True(Text(page, "No airport matches \"no matches\".").IsEffectivelyVisible);

            using var emptyTree = new TempTree();
            var empty = new AirportsViewModel(mount, () => emptyTree.Root);
            page.DataContext = empty;
            await Assert.IsType<AsyncRelayCommand>(empty.Refresh).ExecuteAsync()
                .WaitAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
            window.UpdateLayout();
            Assert.StartsWith("No airports found:", empty.Message, StringComparison.Ordinal);
            Assert.True(Text(page, empty.Message!).IsEffectivelyVisible);
            using var frame = ControlRendering.Render(page);
            Assert.True(frame.Height > 0);
        }
        finally
        {
            window.Close();
            ObservedCommand.PostToUi = originalDispatch;
        }
    });

    private static Button ButtonNamed(Control page, string name) =>
        page.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == name);

    private static TextBlock Text(Control page, string value) =>
        page.GetVisualDescendants().OfType<TextBlock>().First(text => text.Text == value);

    private static async Task Until(Func<bool> ready)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        while (!ready())
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background, timeout.Token);
    }
}
