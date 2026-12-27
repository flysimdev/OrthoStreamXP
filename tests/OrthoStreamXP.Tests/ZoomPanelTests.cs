using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using OrthoStreamXP.Gui;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class ZoomPanelTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Buttons_wheel_and_capture_share_one_viewport(bool dark) => fixture.Dispatch(() =>
    {
        var map = new ZoomPanel { ContentWidth = 1000, ContentHeight = 1000, MaxViewHeight = 400 };
        var output = new ScaleOutput();
        using var binding = map.Bind(ZoomPanel.ScaleProperty, new Binding(nameof(ScaleOutput.Zoom))
        {
            Source = output, Mode = BindingMode.OneWayToSource,
        });
        int clicks = 0;
        var area = new Button { Width = 120, Height = 100 };
        area.Click += (_, _) => clicks++;
        map.Children.Add(area);
        var zoomIn = new Button { Command = map.ZoomIn, Content = "+" };
        var zoomOut = new Button { Command = map.ZoomOut, Content = "-" };
        var fit = new Button { Command = map.ShowAll, Content = "Fit" };
        var buttons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Children = { zoomIn, zoomOut, fit } };
        var scroller = new ScrollViewer { Content = new StackPanel { Children = { map, buttons, new Border { Height = 800 } } } };
        var window = ControlRendering.Show(scroller, dark, 800, 500);
        var priorPost = ObservedCommand.PostToUi;
        ObservedCommand.PostToUi = action =>
        {
            Dispatcher.UIThread.Post(action, DispatcherPriority.Background);
            return true;
        };
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0.4, output.Zoom, 8);
            Assert.True(zoomIn.IsEffectivelyEnabled);
            Assert.False(zoomOut.IsEffectivelyEnabled);
            Assert.False(fit.IsEffectivelyEnabled);

            Click(zoomIn, new Point(8, 8));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0.64, output.Zoom, 8);
            Assert.True(zoomOut.IsEffectivelyEnabled);
            Click(zoomOut, new Point(8, 8));
            Assert.Equal(0.4, output.Zoom, 8);

            Point anchor = map.TranslatePoint(new Point(400, 180), window)!.Value;
            Wheel(1);
            Point whole = map.Viewport.ToMap(new Point(400, 180));
            Wheel(-1);
            for (int i = 0; i < 4; i++) Wheel(0.25);
            Assert.Equal(0.5, map.Scale, 8);
            Assert.Equal(whole.Y, map.Viewport.ToMap(new Point(400, 180)).Y, 8);
            for (int i = 0; i < 4; i++) Wheel(-0.25);
            Assert.Equal(0.4, map.Scale, 8);
            window.MouseWheel(anchor, new Vector(1, 0));
            Assert.Equal(0.4, map.Scale, 8);
            Wheel(0);
            Assert.Equal(0.4, map.Scale, 8);

            Click(area, new Point(10, 10));
            Assert.Equal(1, clicks);
            Point start = area.TranslatePoint(new Point(10, 10), window)!.Value;
            window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(start + new Vector(20, 10), RawInputModifiers.LeftMouseButton);
            window.MouseUp(start + new Vector(20, 10), MouseButton.Left, RawInputModifiers.None);
            Assert.Equal(1, clicks);

            IPointer? pressed = null;
            map.AddHandler(InputElement.PointerPressedEvent, (_, e) => pressed = e.Pointer, RoutingStrategies.Tunnel);
            using var regularCursor = new Cursor(StandardCursorType.Cross);
            map.Cursor = regularCursor;
            window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(start + new Vector(20, 10), RawInputModifiers.LeftMouseButton);
            Assert.NotNull(pressed);
            Assert.Same(map, pressed.Captured);
            Assert.NotSame(regularCursor, map.Cursor);
            pressed.Capture(area);
            window.MouseMove(start + new Vector(25, 10), RawInputModifiers.LeftMouseButton);
            Assert.Same(area, pressed.Captured);
            Assert.Same(regularCursor, map.Cursor);
            window.MouseUp(start + new Vector(25, 10), MouseButton.Left, RawInputModifiers.None);
            Assert.Equal(1, clicks);
            Click(area, new Point(10, 10));
            Assert.Equal(2, clicks);
            map.Cursor = null;

            Wheel(1);
            Dispatcher.UIThread.RunJobs();
            Click(fit, new Point(8, 8));
            Assert.True(map.Viewport.IsFitted);
            Assert.Equal(0, scroller.Offset.Y);
            Wheel(-1);
            Dispatcher.UIThread.RunJobs();
            Assert.True(scroller.Offset.Y > 0);

            scroller.Offset = default;
            map.MaxScale = 0.4;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.False(zoomIn.IsEffectivelyEnabled);
            Assert.Equal(0.4, output.Zoom, 8);

            void Wheel(double delta) => window.MouseWheel(anchor, new Vector(0, delta));
            void Click(Control control, Point at)
            {
                Point point = control.TranslatePoint(at, window)!.Value;
                window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
                window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            }
        }
        finally
        {
            ObservedCommand.PostToUi = priorPost;
            window.Close();
        }
    });

    [Fact]
    public Task Measure_clamps_height_and_uses_content_width_for_an_unbounded_offer() => fixture.Dispatch(() =>
    {
        var map = new ZoomPanel { ContentWidth = 1000, ContentHeight = 500, MinViewHeight = 250, MaxViewHeight = 420 };
        map.Measure(Size.Infinity);
        Assert.Equal(new Size(1000, 420), map.DesiredSize);
        map.Measure(new Size(300, 600));
        Assert.Equal(new Size(300, 250), map.DesiredSize);
        map.Measure(new Size(300, 180));
        Assert.Equal(new Size(300, 180), map.DesiredSize);
        map.MinViewHeight = 480;
        map.Measure(Size.Infinity);
        Assert.Equal(new Size(1000, 480), map.DesiredSize);
    });

    [Fact]
    public void Incremental_magnify_and_cumulative_pinch_use_finite_factors()
    {
        Assert.Equal(1.25, MapInput.MagnifyFactor(0.25));
        Assert.Equal(1, MapInput.MagnifyFactor(-1));
        Assert.Equal(1, MapInput.WheelFactor(double.NaN));
        Assert.True(double.IsFinite(MapInput.WheelFactor(double.MaxValue)));
        double previous = 1;
        Assert.Equal(1.25, MapInput.PinchFactor(1.25, ref previous));
        Assert.Equal(1.2, MapInput.PinchFactor(1.5, ref previous));
        Assert.Equal(1, MapInput.PinchFactor(double.PositiveInfinity, ref previous));
        Assert.Equal(1.5, previous);
    }

    public sealed class ScaleOutput
    {
        public double Zoom { get; set; }
    }
}
