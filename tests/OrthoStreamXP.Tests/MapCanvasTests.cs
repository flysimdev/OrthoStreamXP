using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.Media;
using OrthoStreamXP.Gui;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class MapCanvasTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Presenters_arrange_pictures_and_labels_and_follow_their_current_map(bool dark) => fixture.Dispatch(() =>
    {
        int clicked = 0;
        var picture = new Item(100, 50, 60, 100);
        var label = new Item(100, 50, double.NaN, double.NaN);
        var areas = Layer(picture, () =>
        {
            var button = new Button
            {
                Background = Brushes.Crimson, Content = "x", Padding = default,
                HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            };
            button.Click += (_, _) => clicked++;
            return button;
        });
        var cities = Layer(label, () => new Border { Width = 12, Height = 8 });
        cities.IsHitTestVisible = false;
        var map = new ZoomPanel { ContentWidth = 1000, ContentHeight = 1000, MaxViewHeight = 400, Children = { areas, cities } };
        var other = new ZoomPanel { ContentWidth = 2000, ContentHeight = 2000, MaxViewHeight = 400 };
        var window = ControlRendering.Show(map, dark, 800, 400);
        try
        {
            Control tile = areas.ContainerFromIndex(0)!;
            Control text = cities.ContainerFromIndex(0)!;
            Assert.Equal(new Rect(240, 20, 24, 40), tile.Bounds);
            Assert.Equal(new Rect(240, 20, 12, 8), text.Bounds);
            Point hit = tile.TranslatePoint(new Point(10, 6), window)!.Value;
            window.MouseDown(hit, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(hit, MouseButton.Left, RawInputModifiers.None);
            Assert.Equal(1, clicked);

            picture.X = 200;
            picture.Y = 100;
            picture.Width = 100;
            picture.Height = 50;
            window.UpdateLayout();
            Assert.Equal(new Rect(280, 40, 40, 20), tile.Bounds);
            map.ZoomIn.Execute(null);
            window.UpdateLayout();
            Assert.InRange(tile.Bounds.Width, 63, 65);
            Assert.Equal(new Size(12, 8), text.Bounds.Size);
            double priorY = tile.Bounds.Y;
            var panStart = new Point(60, 110);
            var panEnd = panStart + new Vector(0, 40);
            window.MouseDown(panStart, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(panEnd, RawInputModifiers.LeftMouseButton);
            window.MouseUp(panEnd, MouseButton.Left, RawInputModifiers.None);
            window.UpdateLayout();
            Assert.InRange(tile.Bounds.Y - priorY, 39, 41);
            Assert.Equal(new Size(12, 8), text.Bounds.Size);

            map.Children.Remove(areas);
            other.Children.Add(areas);
            window.Content = other;
            window.UpdateLayout();
            tile = areas.ContainerFromIndex(0)!;
            Assert.Equal(new Rect(240, 20, 20, 10), tile.Bounds);
            map.ShowAll.Execute(null);
            window.UpdateLayout();
            Assert.Equal(new Rect(240, 20, 20, 10), tile.Bounds);
        }
        finally
        {
            window.Close();
        }
    });

    private static ItemsControl Layer(Item item, Func<Control> template)
    {
        var result = new ItemsControl
        {
            ItemsSource = new[] { item },
            ItemsPanel = new FuncTemplate<Panel?>(() => new MapCanvas()),
            ItemTemplate = new FuncDataTemplate<Item>((_, _) => template()),
        };
        result.ContainerPrepared += (_, e) =>
        {
            e.Container.Bind(MapCanvas.XProperty, new Binding(nameof(Item.X)) { Source = item });
            e.Container.Bind(MapCanvas.YProperty, new Binding(nameof(Item.Y)) { Source = item });
            e.Container.Bind(MapCanvas.SpanWidthProperty, new Binding(nameof(Item.Width)) { Source = item });
            e.Container.Bind(MapCanvas.SpanHeightProperty, new Binding(nameof(Item.Height)) { Source = item });
        };
        return result;
    }

    private sealed class Item(double x, double y, double width, double height) : ObservableObject
    {
        private double _x = x, _y = y, _width = width, _height = height;

        public double X { get => _x; set => Set(ref _x, value); }
        public double Y { get => _y; set => Set(ref _y, value); }
        public double Width { get => _width; set => Set(ref _width, value); }
        public double Height { get => _height; set => Set(ref _height, value); }
    }
}
