using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OrthoStreamXP.Gui;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class SceneryViewTests(HeadlessSession fixture)
{
    private const string PacksFile = "Custom Scenery/scenery_packs.ini";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Show_in_list_centers_the_retained_row_and_clamps_both_ends(bool dark) => fixture.Dispatch(() =>
    {
        using var tree = new TempTree();
        using var mount = new MountController(tree.PathOf("settings.ini"));
        var model = CreateModel(tree, mount, 35);
        var view = new SceneryView { DataContext = model };
        var window = ControlRendering.Show(view, dark, 1000, 640);
        try
        {
            var list = view.FindControl<ItemsControl>("List")!;
            var scroller = view.FindControl<ScrollViewer>("Scroller")!;
            var editor = view.FindControl<TextBox>("SearchBox")!;
            Assert.Same(model.Shown, list.ItemsSource);

            foreach (int index in new[] { 17, 0, 34 })
            {
                var row = model.Rows[index];
                scroller.Offset = default;
                model.Search = row.Name;
                Flush(window);
                Assert.Same(row, Assert.Single(list.Items));
                var show = list.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Show in list"));
                Assert.True(show.IsEffectivelyVisible);
                show.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Flush(window);
                Assert.Equal("", editor.Text);
                Assert.Equal("", model.Search);
                Assert.Same(row, list.Items[index]);
                var container = list.ContainerFromItem(row)!;
                var card = container.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("highlighted"));
                Assert.Equal(new Thickness(2), card.BorderThickness);
                Assert.Equal(new Thickness(15, 11), card.Padding);
                Assert.True(view.TryFindResource("AccentFillColorDefaultBrush", window.ActualThemeVariant, out object? accent));
                Assert.Same(accent, card.BorderBrush);
                if (index == 0) Assert.Equal(0, scroller.Offset.Y);
                else if (index == 34) Assert.Equal(scroller.Extent.Height - scroller.Viewport.Height, scroller.Offset.Y, 3);
                else
                {
                    var viewport = scroller.GetVisualDescendants().OfType<ScrollContentPresenter>().Single(p => p.TemplatedParent == scroller);
                    double center = container.TranslatePoint(new Point(0, container.Bounds.Height / 2), viewport)!.Value.Y;
                    Assert.Equal(scroller.Viewport.Height / 2, center, 1);
                }
            }
            using var frame = ControlRendering.Render(view);
            Assert.True(frame.Width > 0);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Drag_uses_original_gaps_and_cancels_on_capture_loss_search_and_disk_conflict(bool dark) => fixture.Dispatch(() =>
    {
        using var tree = new TempTree();
        using var mount = new MountController(tree.PathOf("settings.ini"));
        var model = CreateModel(tree, mount, 5);
        var view = new SceneryView { DataContext = model };
        var window = ControlRendering.Show(view, dark, 1000, 900);
        try
        {
            Flush(window);
            var list = view.FindControl<ItemsControl>("List")!;
            var layer = AdornerLayer.GetAdornerLayer(view)!;
            var first = model.Rows[0];
            var last = model.Rows[^1];
            Point Top(int index) => At(list.ContainerFromIndex(index)!, window, 0.15);
            Point Bottom(int index) => At(list.ContainerFromIndex(index)!, window, 0.85);
            void Start(int from, Point target)
            {
                window.MouseDown(Top(from), MouseButton.Left);
                window.MouseMove(target, RawInputModifiers.LeftMouseButton);
                Assert.Single(layer.Children.OfType<Image>());
            }

            Point end = Bottom(4);
            Start(0, end);
            window.MouseUp(end, MouseButton.Left);
            Flush(window);
            Assert.Same(first, model.Rows[^1]);
            Assert.Empty(layer.Children.OfType<Image>());

            Point start = Top(0);
            Start(4, start);
            window.MouseUp(start, MouseButton.Left);
            Flush(window);
            Assert.Same(first, model.Rows[0]);
            Assert.Same(last, model.Rows[^1]);

            var toggle = list.ContainerFromIndex(0)!.GetVisualDescendants().OfType<CheckBox>().Single();
            Point onSwitch = At(toggle, window, 0.5);
            window.MouseDown(onSwitch, MouseButton.Left);
            window.MouseUp(onSwitch, MouseButton.Left);
            Assert.False(first.IsEnabled);
            string unchanged = File.ReadAllText(tree.PathOf(PacksFile));

            end = Bottom(4);
            Start(0, end);
            window.MouseUp(new Point(4, 4), MouseButton.Left);
            Assert.Empty(layer.Children.OfType<Image>());
            Assert.Equal(unchanged, File.ReadAllText(tree.PathOf(PacksFile)));

            Start(0, end);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, "");
            window.MouseUp(end, MouseButton.Left);
            Assert.Empty(layer.Children.OfType<Image>());
            Assert.Equal(unchanged, File.ReadAllText(tree.PathOf(PacksFile)));

            Start(0, end);
            IPointer? pointer = null;
            void SavePointer(object? sender, PointerEventArgs e) => pointer = e.Pointer;
            // A handled routed move still reaches this observer through the tunnel.
            view.AddHandler(InputElement.PointerMovedEvent, SavePointer, RoutingStrategies.Tunnel, handledEventsToo: true);
            window.MouseMove(end - new Vector(0, 2), RawInputModifiers.LeftMouseButton);
            Assert.NotNull(pointer);
            pointer.Capture(null);
            view.RemoveHandler(InputElement.PointerMovedEvent, SavePointer);
            window.MouseUp(end, MouseButton.Left);
            Assert.Empty(layer.Children.OfType<Image>());
            Assert.Equal(unchanged, File.ReadAllText(tree.PathOf(PacksFile)));

            model.Search = "package";
            Flush(window);
            Assert.Equal(5, list.ItemCount);
            window.MouseDown(Top(0), MouseButton.Left);
            window.MouseMove(Bottom(4), RawInputModifiers.LeftMouseButton);
            window.MouseUp(Bottom(4), MouseButton.Left);
            Assert.Empty(layer.Children.OfType<Image>());
            Assert.Equal(unchanged, File.ReadAllText(tree.PathOf(PacksFile)));

            model.Search = "";
            Flush(window);
            end = Bottom(4);
            Start(0, end);
            string changed = unchanged + "SCENERY_PACK Custom Scenery/External/\n";
            File.WriteAllText(tree.PathOf(PacksFile), changed);
            window.MouseUp(end, MouseButton.Left);
            Flush(window);
            Assert.Equal(changed, File.ReadAllText(tree.PathOf(PacksFile)));
            Assert.Equal("External", model.Rows[^1].Name);
            Assert.Empty(layer.Children.OfType<Image>());
            Assert.All(Enumerable.Range(0, list.ItemCount), i => Assert.Null(list.ContainerFromIndex(i)!.RenderTransform));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Stationary_edge_scroll_and_pending_search_are_canceled_cleanly(bool dark) => fixture.Dispatch(async () =>
    {
        using var tree = new TempTree();
        using var mount = new MountController(tree.PathOf("settings.ini"));
        var model = CreateModel(tree, mount, 30);
        var view = new SceneryView { DataContext = model };
        var window = ControlRendering.Show(view, dark, 1000, 640);
        try
        {
            var editor = view.FindControl<TextBox>("SearchBox")!;
            var list = view.FindControl<ItemsControl>("List")!;
            var scroller = view.FindControl<ScrollViewer>("Scroller")!;
            Assert.True(editor.Focus());
            window.KeyTextInput("Package 15");
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, "");
            Assert.Equal("", editor.Text);
            Assert.Equal("", model.Search);
            window.KeyTextInput("Package 21");
            await Until(() => model.Search == "Package 21").ConfigureAwait(true);
            Assert.Equal("Package 21", Assert.IsType<SceneryPackRow>(Assert.Single(list.Items)).Name);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, "");
            Flush(window);
            Assert.Equal(30, list.ItemCount);

            string original = File.ReadAllText(tree.PathOf(PacksFile));
            var viewport = scroller.GetVisualDescendants().OfType<ScrollContentPresenter>().Single(p => p.TemplatedParent == scroller);
            Point edge = viewport.TranslatePoint(new Point(110, viewport.Bounds.Height - 9), window)!.Value;
            window.MouseDown(At(list.ContainerFromIndex(0)!, window, 0.5), MouseButton.Left);
            window.MouseMove(edge, RawInputModifiers.LeftMouseButton);
            await Until(() => scroller.Offset.Y > 0).ConfigureAwait(true);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, "");
            window.MouseUp(edge, MouseButton.Left);
            Assert.Empty(AdornerLayer.GetAdornerLayer(view)!.Children.OfType<Image>());
            Assert.Equal(original, File.ReadAllText(tree.PathOf(PacksFile)));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Reorder_rebinds_after_context_replacement_hiding_and_detach(bool dark) => fixture.Dispatch(() =>
    {
        using var tree = new TempTree();
        using var mount = new MountController(tree.PathOf("settings.ini"));
        var first = CreateModel(tree, mount, 5);
        var second = CreateModel(tree, mount, 5);
        var view = new SceneryView { DataContext = first };
        var window = ControlRendering.Show(view, dark, 1000, 900);
        try
        {
            var list = view.FindControl<ItemsControl>("List")!;
            var layer = AdornerLayer.GetAdornerLayer(view)!;
            Point End() => At(list.ContainerFromIndex(4)!, window, 0.85);
            void Start()
            {
                window.MouseDown(At(list.ContainerFromIndex(0)!, window, 0.2), MouseButton.Left);
                window.MouseMove(End(), RawInputModifiers.LeftMouseButton);
                Assert.Single(layer.Children.OfType<Image>());
            }

            string initial = File.ReadAllText(tree.PathOf(PacksFile));
            Point end = End();
            Start();
            view.DataContext = null;
            view.DataContext = second;
            Flush(window);
            window.MouseUp(end, MouseButton.Left);
            Assert.Empty(layer.Children.OfType<Image>());
            Assert.Same(second.Shown, list.ItemsSource);

            end = End();
            Start();
            view.IsVisible = false;
            window.MouseUp(end, MouseButton.Left);
            Assert.Empty(layer.Children.OfType<Image>());
            view.IsVisible = true;
            Flush(window);

            end = End();
            Start();
            window.Content = null;
            window.MouseUp(end, MouseButton.Left);
            Assert.Empty(layer.Children.OfType<Image>());
            Assert.Equal(initial, File.ReadAllText(tree.PathOf(PacksFile)));
            window.Content = view;
            Flush(window);

            var moved = second.Rows[0];
            end = End();
            Start();
            window.MouseUp(end, MouseButton.Left);
            Assert.Same(moved, second.Rows[^1]);
            Assert.Equal("Package 00", first.Rows[0].Name);
            Assert.Empty(layer.Children.OfType<Image>());
        }
        finally { window.Close(); }
    });

    private static SceneryViewModel CreateModel(TempTree tree, MountController mount, int count)
    {
        tree.WriteText(PacksFile, string.Concat(Enumerable.Range(0, count).Select(i => $"SCENERY_PACK Custom Scenery/Package {i:D2}/\n")));
        var model = new SceneryViewModel(mount, () => tree.Root);
        model.OnShown();
        return model;
    }

    private static Point At(Control control, Window window, double fraction) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height * fraction), window)!.Value;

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
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background, timeout.Token);
    }
}
