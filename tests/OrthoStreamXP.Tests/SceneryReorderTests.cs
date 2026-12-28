using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OrthoStreamXP.Gui;
using OrthoStreamXP.Scenery;
using Inputs = Avalonia.Input.RawInputModifiers;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class SceneryReorderTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData(false, 0, 4, 3)]
    [InlineData(true, 0, 3, 2)]
    [InlineData(false, 3, 0, 0)]
    [InlineData(true, 3, 0, 0)]
    [InlineData(false, 1, 1, 1)]
    [InlineData(true, 1, 2, 1)]
    public Task Drop_uses_the_original_gap_once_and_keeps_the_same_rows(bool dark, int from, int gap, int to) => fixture.Dispatch(() =>
    {
        using var view = new ReorderFixture(dark);
        var original = view.Model.Rows.ToList();
        var selected = original[from];
        Point start = view.RowPoint(from, from == 0 ? 16 : 100, 20);
        Point target = gap < original.Count ? view.RowPoint(gap, 100, 8) : view.RowPoint(gap - 1, 100, 36);
        view.Down(start);
        view.Move(target);
        Assert.True(view.Reorder.IsDragging);
        var ghost = Assert.IsType<Image>(view.Layer.Children[^1]);
        Point downOnPage = view.Window.TranslatePoint(start, view.Page)!.Value;
        Point upOnPage = view.Window.TranslatePoint(target, view.Page)!.Value;
        Point expectedGhost = view.Page.TranslatePoint(new Point(0, upOnPage.Y - 20), view.Layer)!.Value;
        Assert.Equal(expectedGhost.X, Canvas.GetLeft(ghost), 6);
        Assert.Equal(expectedGhost.Y, Canvas.GetTop(ghost), 6);
        view.Move(target + new Vector(20, 1));
        Assert.Equal(expectedGhost.X, Canvas.GetLeft(ghost), 6);
        view.Up(target);
        view.Refresh();

        original.RemoveAt(from);
        original.Insert(to, selected);
        Assert.Equal(original, view.Model.Rows);
        Assert.Equal(original, view.Model.Shown);
        Assert.Equal(original.Select(row => row.Path), view.ReadPaths());
        Assert.False(view.Reorder.IsDragging);
        Assert.Equal(view.InitialAdorners, view.Layer.Children.Count);
        Assert.All(view.List.GetRealizedContainers(), container => Assert.Null(container.RenderTransform));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Buttons_switches_and_short_presses_do_not_arm_reordering(bool dark) => fixture.Dispatch(() =>
    {
        using var view = new ReorderFixture(dark);
        Point row = view.RowPoint(0, 90, 20), end = view.RowPoint(3, 100, 36);
        string previous = view.FileText;
        view.Down(row);
        view.Move(row + new Vector(1, 1));
        view.Up(row);
        Assert.False(view.Reorder.IsDragging);

        Button button = view.RowControl(0).GetVisualDescendants().OfType<Button>().Single(b => b is not CheckBox);
        Point buttonAt = button.TranslatePoint(button.Bounds.Center - button.Bounds.Position, view.Window)!.Value;
        view.Down(buttonAt);
        view.Move(end);
        Assert.False(view.Reorder.IsDragging);
        view.Up(end);
        view.Down(buttonAt);
        view.Up(buttonAt);
        Assert.Equal(1, view.ButtonClicks);
        Assert.Equal(previous, view.FileText);

        var check = view.RowControl(0).GetVisualDescendants().OfType<CheckBox>().Single();
        Point checkAt = check.TranslatePoint(new Point(12, 12), view.Window)!.Value;
        view.Down(checkAt);
        view.Move(end);
        Assert.False(view.Reorder.IsDragging);
        view.Up(end);
        view.Down(checkAt);
        view.Up(checkAt);
        Assert.False(view.Model.Rows[0].IsEnabled);
        Assert.Contains("SCENERY_PACK_DISABLED Custom Scenery/Pack 000/", view.FileText, StringComparison.Ordinal);
        Assert.Equal(view.InitialAdorners, view.Layer.Children.OfType<Image>().Count());
    });

    [Theory]
    [InlineData(false, "escape")]
    [InlineData(true, "escape")]
    [InlineData(false, "outside")]
    [InlineData(true, "capture")]
    [InlineData(false, "search")]
    [InlineData(true, "deactivation")]
    [InlineData(false, "rows")]
    [InlineData(true, "context")]
    [InlineData(false, "detach")]
    [InlineData(true, "dispose")]
    public Task Cancel_paths_leave_disk_untouched_and_remove_the_ghost(bool dark, string reason) => fixture.Dispatch(async () =>
    {
        using var view = new ReorderFixture(dark);
        var paths = view.ReadPaths();
        Point start = view.RowPoint(1, 100, 20), target = view.RowPoint(3, 100, 36);
        view.Search.Focus();
        view.Down(start);
        view.Move(target);
        Assert.True(view.Reorder.IsDragging);
        switch (reason)
        {
            case "escape":
                view.Escape();
                break;
            case "outside":
                target = new Point(target.X, view.Window.Bounds.Height - 4);
                view.Move(target);
                view.Up(target);
                break;
            case "capture":
                view.Pointer!.Capture(view.Search);
                await ReorderFixture.DispatchInterval();
                Assert.False(view.Reorder.IsDragging);
                Assert.Same(view.Search, view.Pointer.Captured);
                break;
            case "search":
                view.Model.Search = "Pack";
                Assert.Equal(4, view.Model.Shown.Count);
                Assert.False(view.Model.CanDrag);
                break;
            case "deactivation":
                view.Window.Hide();
                Dispatcher.UIThread.RunJobs();
                Assert.False(view.Reorder.IsDragging);
                view.Window.Show();
                break;
            case "rows":
                view.Model.Refresh.Execute(null);
                break;
            case "context":
                view.Page.DataContext = new object();
                break;
            case "detach":
                view.Window.Content = null;
                break;
            default:
                view.Reorder.Dispose();
                break;
        }

        if (reason != "outside") view.Up(target);
        view.Refresh();
        Assert.False(view.Reorder.IsDragging);
        Assert.Empty(view.Layer.Children.OfType<Image>());
        Assert.Equal(paths, view.ReadPaths());

        if (reason == "search")
        {
            view.Search.Focus();
            view.Escape();
            Assert.Equal("", view.Model.Search);
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Stale_disk_order_reloads_and_an_io_error_keeps_the_existing_rows(bool dark) => fixture.Dispatch(() =>
    {
        using var view = new ReorderFixture(dark);
        string before = view.FileText;
        var original = view.Model.Rows.ToArray();
        Point start = view.RowPoint(0, 100, 15), end = view.RowPoint(3, 100, 36);
        view.Down(start);
        view.Move(end);
        Assert.True(view.Reorder.IsDragging);
        using (File.Open(view.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
            view.Up(end);
        Assert.NotNull(view.Model.Message);
        Assert.Contains("Could not move", view.Model.Message, StringComparison.Ordinal);
        Assert.Equal(original, view.Model.Rows);
        Assert.Equal(before, view.FileText);

        view.Down(start);
        view.Move(end);
        Assert.True(view.Reorder.IsDragging);
        var disk = new SceneryPackList(view.Model.CustomScenery!);
        Assert.True(disk.MoveTo(original[1].Path, 3));
        string changed = view.FileText;
        view.Up(end);
        Assert.Equal(changed, view.FileText);
        Assert.NotSame(original[0], view.Model.Rows[0]);
        Assert.Equal(original[1].Path, view.Model.Rows[^1].Path);
        Assert.Empty(view.Layer.Children.OfType<Image>());
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Mount_start_cancels_an_active_drag(bool dark) => fixture.Dispatch(async () =>
    {
        using var driver = new UnavailableDriver();
        using var view = new ReorderFixture(dark, driver: driver);
        Point start = view.RowPoint(0, 100, 15), end = view.RowPoint(3, 100, 36);
        var order = view.ReadPaths();
        view.Down(start);
        view.Move(end);
        Assert.True(view.Reorder.IsDragging);
        Task startup = view.Mount.StartAsync();
        try
        {
            Assert.Equal(MountState.Starting, view.Mount.State);
            Assert.False(view.Reorder.IsDragging);
            view.Up(end);
            Assert.Equal(order, view.ReadPaths());
            Assert.Empty(view.Layer.Children.OfType<Image>());
        }
        finally
        {
            driver.Release();
            await startup.WaitAsync(TestContext.Current.CancellationToken);
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Stationary_edges_scroll_recompute_the_gap_and_stop_at_limits_or_outside(bool dark) => fixture.Dispatch(async () =>
    {
        using var view = new ReorderFixture(dark, 232);
        view.SetOffset(32);
        Point start = view.RowPoint(2, 100, 20);
        var moving = view.Model.Rows[2];
        Point top = view.ViewportPoint(100, 10);
        Point bottom = view.ViewportPoint(100, view.Viewport.Bounds.Height - 10);
        view.Down(start);
        view.Move(top);
        await view.WaitForOffset(() => view.Scroller.Offset.Y == 0);
        await ReorderFixture.DispatchInterval();
        Assert.Equal(0, view.Scroller.Offset.Y);
        Assert.True(view.Reorder.IsDragging);

        view.Move(bottom);
        await view.WaitForOffset(() => view.Scroller.Offset.Y >= 48);
        Point outside = view.ViewportPoint(-12, view.Viewport.Bounds.Height - 10);
        view.Move(outside);
        double stopped = view.Scroller.Offset.Y;
        await ReorderFixture.DispatchInterval();
        Assert.Equal(stopped, view.Scroller.Offset.Y);
        Assert.True(view.Reorder.IsDragging);
        view.Move(bottom);
        await view.WaitForOffset(() => view.Scroller.Offset.Y > stopped);

        // Move to the final screenful while still holding the same pointer and leave it at the bottom edge.
        double maximum = view.Scroller.Extent.Height - view.Scroller.Viewport.Height;
        view.SetOffset(maximum - 16);
        await view.WaitForOffset(() => view.Scroller.Offset.Y == maximum);
        Assert.True(view.Reorder.IsDragging);
        view.Up(bottom);
        view.Refresh();
        Assert.False(view.Reorder.IsDragging);
        Assert.Same(moving, view.Model.Rows[^1]);
        Assert.Equal(moving.Path, view.ReadPaths()[^1]);
        Assert.Empty(view.Layer.Children.OfType<Image>());
        await ReorderFixture.DispatchInterval();
        Assert.Equal(maximum, view.Scroller.Offset.Y, 6);
    });

    private sealed class ReorderFixture : IDisposable
    {
        private readonly TempTree _tree = new();

        internal ReorderFixture(bool dark, int packs = 4, IMountDriver? driver = null)
        {
            Mount = new MountController(driverFactory: driver is null ? null : () => driver);
            string header = "I\n1000 Version\nSCENERY\n\n";
            string lines = string.Concat(Enumerable.Range(0, packs).Select(i =>
                string.Create(CultureInfo.InvariantCulture, $"SCENERY_PACK Custom Scenery/Pack {i:000}/\n")));
            FilePath = _tree.WriteText("X-Plane/Custom Scenery/scenery_packs.ini", header + lines);
            Model = new SceneryViewModel(Mount, () => _tree.PathOf("X-Plane"));
            Model.OnShown();
            List = new ItemsControl
            {
                ItemsSource = Model.Shown,
                ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel()),
                ItemTemplate = new FuncDataTemplate<SceneryPackRow>((row, _) => CreateCard(row!)),
            };
            Scroller = new ScrollViewer { Content = List };
            Page = new Grid
            {
                DataContext = Model, Margin = new Thickness(18, 14, 10, 18), RowDefinitions = new RowDefinitions("Auto,*"),
                Children = { Search, Scroller },
            };
            Grid.SetRow(Scroller, 1);
            Page.AddHandler(InputElement.PointerPressedEvent, (_, e) => Pointer = e.Pointer, RoutingStrategies.Tunnel);
            Window = ControlRendering.Show(Page, dark, 580, 340);
            Layer = AdornerLayer.GetAdornerLayer(Page)!;
            Assert.NotNull(Layer);
            InitialAdorners = Layer.Children.Count;
            Reorder = new SceneryReorder(Page, Scroller, List, Model);
        }

        internal string FilePath { get; }
        internal string FileText => File.ReadAllText(FilePath);
        internal MountController Mount { get; }
        internal SceneryViewModel Model { get; }
        internal ItemsControl List { get; }
        internal ScrollViewer Scroller { get; }
        internal ScrollContentPresenter Viewport => List.FindAncestorOfType<ScrollContentPresenter>()!;
        internal TextBox Search { get; } = new();
        internal Grid Page { get; }
        internal Window Window { get; }
        internal AdornerLayer Layer { get; }
        internal int InitialAdorners { get; }
        internal IPointer? Pointer { get; private set; }
        internal SceneryReorder Reorder { get; }
        internal int ButtonClicks { get; private set; }

        internal string[] ReadPaths() => [.. new SceneryPackList(Model.CustomScenery!).Read().Select(row => row.Path)];
        internal Point RowPoint(int index, double x, double y) => RowControl(index).TranslatePoint(new Point(x, y), Window)!.Value;
        internal Control RowControl(int index) => List.ContainerFromIndex(index)!;
        internal Point ViewportPoint(double x, double y) => Viewport.TranslatePoint(new Point(x, y), Window)!.Value;
        internal void Down(Point at) => Window.MouseDown(at, MouseButton.Left, Inputs.None);
        internal void Move(Point at) => Window.MouseMove(at, Inputs.LeftMouseButton);
        internal void Up(Point at) => Window.MouseUp(at, MouseButton.Left, Inputs.None);
        internal void Escape() => Window.KeyPress(Key.Escape, Inputs.None, PhysicalKey.Escape, null);

        internal void SetOffset(double y)
        {
            Scroller.Offset = new Vector(0, y);
            Refresh();
        }

        internal void Refresh()
        {
            Window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }

        internal async Task WaitForOffset(Func<bool> condition)
        {
            if (condition()) return;
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Scroller.ScrollChanged += OnScroll;
            try { await reached.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken); }
            finally { Scroller.ScrollChanged -= OnScroll; }

            void OnScroll(object? sender, ScrollChangedEventArgs e)
            {
                if (condition()) reached.TrySetResult();
            }
        }

        internal static async Task DispatchInterval()
        {
            var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            IDisposable timer = DispatcherTimer.RunOnce(() => completed.TrySetResult(), TimeSpan.FromMilliseconds(90));
            try { await completed.Task.WaitAsync(TestContext.Current.CancellationToken); }
            finally { timer.Dispose(); }
        }

        private Grid CreateCard(SceneryPackRow row)
        {
            var grip = new Border { Width = 20, Height = 20, Background = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Center };
            var name = new TextBlock { Text = row.Name, VerticalAlignment = VerticalAlignment.Center };
            var check = new CheckBox();
            check.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(SceneryPackRow.IsEnabled)) { Source = row, Mode = BindingMode.TwoWay });
            var action = new Button { Content = "Show", VerticalAlignment = VerticalAlignment.Center };
            action.Click += (_, _) => ButtonClicks++;
            Grid.SetColumn(name, 1);
            Grid.SetColumn(check, 2);
            Grid.SetColumn(action, 3);
            return new Grid
            {
                Height = 44, Background = Brushes.Transparent, ColumnDefinitions = new ColumnDefinitions("36,*,50,80"),
                Children = { grip, name, check, action },
            };
        }

        public void Dispose()
        {
            try
            {
                Reorder.Dispose();
                Window.Close();
            }
            finally
            {
                Mount.Dispose();
                _tree.Dispose();
            }
        }
    }

    private sealed class UnavailableDriver : IMountDriver, IDisposable
    {
        private readonly ManualResetEventSlim _release = new();

        public DriverInfo Detect()
        {
            if (!_release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("The driver fixture was not released.");
            return new DriverInfo("Test driver", false, new Uri("https://example.test/driver"), null);
        }

        public ISceneryMountHost Create(SceneryFileOperations files, string volumeLabel) =>
            throw new InvalidOperationException("The unavailable driver cannot mount.");

        internal void Release() => _release.Set();
        public void Dispose() => _release.Dispose();
    }
}
