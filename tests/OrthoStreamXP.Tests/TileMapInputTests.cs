using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using OrthoGlobalXP.Geo;
using OrthoStreamXP.Gui;
using Inputs = Avalonia.Input.RawInputModifiers;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class TileMapInputTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Primary_and_secondary_gestures_keep_their_selection_and_pan_semantics(bool dark) => fixture.Dispatch(() =>
    {
        TileCoordinate first = new(-1, -1), second = new(0, 0), northwest = new(0, -1);
        var model = new TileMapModel();
        model.SetAvailable([first, second, northwest]);
        var map = new TileMapView { Model = model };
        map.CenterOn(0, 0, 100);
        TileCoordinate? hover = null;
        map.HoverChanged += (_, tile) => hover = tile;
        int changes = 0;
        model.Changed += (_, _) => changes++;
        var window = ControlRendering.Show(map, dark, 800, 500);
        try
        {
            Point a = At(-0.5, -0.5), b = At(0.5, 0.5);
            window.MouseMove(a);
            Assert.Equal(first, hover);
            Assert.Equal(second, map.TileAt(At(0.001, 0.001)));
            Assert.Equal(first, map.TileAt(At(-0.001, -0.001)));
            Assert.Null(map.TileAt(new Point(-1, 30)));
            window.MouseMove(b);
            Assert.Equal(second, hover);

            Drag(a, a + new Vector(4, 0), MouseButton.Left, Inputs.None);
            Assert.Equal(first, Assert.Single(model.Selected));
            Assert.Equal(1, changes);
            Drag(a, a + new Vector(4.1, 0), MouseButton.Left, Inputs.None);
            Assert.Equal(first, Assert.Single(model.Selected));
            Assert.Equal(1, changes);
            Assert.NotEqual(a, At(-0.5, -0.5));
            map.CenterOn(0, 0);
            a = At(-0.5, -0.5);
            b = At(0.5, 0.5);

            Drag(b, a, MouseButton.Left, Inputs.Shift | Inputs.Control);
            Assert.Equal(3, model.Selected.Count);
            Assert.Equal(2, changes);
            Drag(a, b, MouseButton.Left, Inputs.Control);
            Assert.Empty(model.Selected);
            Assert.Equal(3, changes);
            Drag(b, b, MouseButton.Left, Inputs.Shift);
            Assert.Equal(second, Assert.Single(model.Selected));
            if (OperatingSystem.IsMacOS())
            {
                Drag(b, b, MouseButton.Left, Inputs.Meta);
                Assert.Empty(model.Selected);
                Drag(b, b, MouseButton.Left, Inputs.Shift);
            }
            Drag(b, b, MouseButton.Right, Inputs.Control);
            Drag(b, b, MouseButton.Middle, Inputs.None);
            Assert.Equal(second, Assert.Single(model.Selected));

            int before = changes;
            Drag(b, b + new Vector(30, 10), MouseButton.Right, Inputs.None);
            Assert.NotEqual(b, At(0.5, 0.5));
            b = At(0.5, 0.5);
            Drag(b, b + new Vector(-30, -10), MouseButton.Middle, Inputs.None);
            Assert.Equal(before, changes);
            b = At(0.5, 0.5);
            window.MouseDown(b, MouseButton.Left, Inputs.Shift);
            window.MouseMove(At(-0.5, -0.5), Inputs.Shift | Inputs.LeftMouseButton);
            window.KeyPress(Key.Escape, Inputs.None, PhysicalKey.Escape, null);
            window.MouseUp(At(-0.5, -0.5), MouseButton.Left, Inputs.None);
            Assert.Equal(before, changes);

            window.MouseDown(b, MouseButton.Left, Inputs.Shift);
            window.MouseMove(At(-0.5, -0.5), Inputs.Shift | Inputs.LeftMouseButton);
            window.Content = null;
            Assert.Null(hover);
            window.MouseUp(a, MouseButton.Left, Inputs.None);
            Assert.Equal(before, changes);

            window.Content = map;
            window.UpdateLayout();
            a = At(-0.5, -0.5);
            Drag(a, new Point(900, -100), MouseButton.Left, Inputs.Shift);
            Assert.Equal(3, model.Selected.Count);
            Assert.Equal(before + 1, changes);
            Drag(At(1.5, 1.5), At(1.5, 1.5), MouseButton.Left, Inputs.None);
            Assert.Equal(3, model.Selected.Count);
            Assert.Equal(before + 2, changes);

            Point At(double lon, double lat) => map.TranslatePoint(map.ToScreen(lon, lat), window)!.Value;
            void Drag(Point start, Point end, MouseButton button, Inputs keys)
            {
                Inputs held = button switch
                {
                    MouseButton.Right => Inputs.RightMouseButton,
                    MouseButton.Middle => Inputs.MiddleMouseButton,
                    _ => Inputs.LeftMouseButton,
                };
                window.MouseDown(start, button, keys);
                if (end != start) window.MouseMove(end, keys | held);
                window.MouseUp(end, button, keys);
            }
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Another_pointer_and_an_ambiguous_mouse_chord_cannot_commit_a_selection(bool dark) => fixture.Dispatch(() =>
    {
        var tile = new TileCoordinate(50, 14);
        var model = new TileMapModel();
        model.SetAvailable([tile]);
        var map = new TileMapView { Model = model };
        map.CenterOn(50.5, 14.5, 120);
        var window = ControlRendering.Show(map, dark, 800, 500);
        try
        {
            var at = new Point(400, 250);
            IPointer? mouse = null;
            map.AddHandler(InputElement.PointerPressedEvent, (_, e) => mouse ??= e.Pointer, RoutingStrategies.Tunnel);
            window.MouseDown(at, MouseButton.Left, Inputs.Shift);
            Assert.NotNull(mouse);
            Assert.Same(map, mouse.Captured);

            using var second = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, false);
            var down = new PointerPointProperties(Inputs.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
            var up = new PointerPointProperties(Inputs.None, PointerUpdateKind.LeftButtonReleased);
            map.RaiseEvent(new PointerPressedEventArgs(map, second, window, at, 0, down, KeyModifiers.None, 1));
            map.RaiseEvent(new PointerReleasedEventArgs(map, second, window, at, 0, up, KeyModifiers.None, MouseButton.Left));
            Assert.Empty(model.Selected);
            Assert.Null(second.Captured);
            Assert.Same(map, mouse.Captured);
            mouse.Capture(null);
            window.MouseUp(at, MouseButton.Left, Inputs.Shift);
            Assert.Empty(model.Selected);

            window.MouseDown(at, MouseButton.Left, Inputs.Shift);
            window.MouseDown(at, MouseButton.Right, Inputs.Shift | Inputs.LeftMouseButton);
            window.MouseMove(at + new Vector(20, 10), Inputs.Shift | Inputs.LeftMouseButton | Inputs.RightMouseButton);
            window.MouseUp(at, MouseButton.Right, Inputs.LeftMouseButton);
            window.MouseUp(at, MouseButton.Left, Inputs.None);
            Assert.Empty(model.Selected);

            window.MouseDown(at, MouseButton.Left, Inputs.None);
            window.MouseUp(at, MouseButton.Left, Inputs.None);
            Assert.Equal(tile, Assert.Single(model.Selected));
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Fractional_wheel_keeps_the_cursor_anchor_and_is_consumed_at_both_limits(bool dark) => fixture.Dispatch(() =>
    {
        var map = new TileMapView { Height = 460 };
        map.Frame(14, 50, 14, 50, 120);
        var scroll = new ScrollViewer
        {
            Content = new StackPanel { Children = { map, new Border { Height = 800 } } },
        };
        var window = ControlRendering.Show(scroll, dark, 1000, 500);
        try
        {
            var mid = new Point(map.Bounds.Width / 2, map.Bounds.Height / 2);
            Assert.Equal(120, map.PixelsPerDegree, 8);
            var (midLon, midLat) = map.ToGeo(mid);
            Assert.Equal(14, midLon, 8);
            Assert.Equal(50, midLat, 8);
            var at = mid + new Vector(60, -50);
            Point position = map.TranslatePoint(at, window)!.Value;
            var (lon, lat) = map.ToGeo(at);
            window.MouseWheel(position, new Vector(0, 1));
            Assert.Equal(150, map.PixelsPerDegree, 8);
            window.MouseWheel(position, new Vector(0, -1));
            for (int i = 0; i < 4; i++) window.MouseWheel(position, new Vector(0, 0.25));
            Assert.Equal(150, map.PixelsPerDegree, 8);
            var (afterLon, afterLat) = map.ToGeo(at);
            Assert.Equal(lon, afterLon, 8);
            Assert.Equal(lat, afterLat, 8);
            map.ZoomBy(1e-9);
            Assert.Equal(1.5, map.PixelsPerDegree, 8);
            window.MouseWheel(position, new Vector(0, -1));
            Assert.Equal(1.5, map.PixelsPerDegree, 8);
            map.ZoomBy(1e12);
            Assert.Equal(256.0 * (1 << 16) / 360, map.PixelsPerDegree, 8);
            window.MouseWheel(position, new Vector(0, 1));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, scroll.Offset.Y);
            map.CenterOn(90, 0, 80);
            Assert.Null(map.TileAt(mid));
            Assert.Null(map.TileAt(mid - new Vector(0, 10)));
            Assert.NotNull(map.TileAt(mid + new Vector(0, 10)));
        }
        finally
        {
            window.Close();
        }
    });
}
