using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.Styling;
using OrthoGlobalXP.Airports;
using OrthoGlobalXP.Geo;
using OrthoStreamXP.Gui;
using OrthoStreamXP.Setup;
using SkiaSharp;
using GlobalCity = OrthoGlobalXP.Regions.City;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class TileMapViewTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Tile_shades_edges_and_mutable_brushes_follow_the_active_model(bool dark) => fixture.Dispatch(() =>
    {
        TileCoordinate first = new(50, 14), second = new(50, 15);
        var model = new TileMapModel();
        model.SetAvailable([first, second]);
        model.Select([first, second], true);
        model.SetBuilt([second]);
        var picked = new SolidColorBrush(Color.Parse("#3D8BFD"));
        var map = new TileMapView { Model = model, PickedBrush = picked };
        map.Frame(14, 50, 16, 51, 400);
        var window = ControlRendering.Show(map, dark, 1000, 900);
        try
        {
            using var initial = ControlRendering.Render(map);
            Assert.Equal(new SKColor(61, 139, 253), At(initial, 14.5, 50.5));
            Assert.Equal(new SKColor(54, 151, 180), At(initial, 15.5, 50.5));
            Assert.NotEqual(At(initial, 14, 50.5), At(initial, 15, 50.5));

            CheckState(MapTileState.Building, new SKColor(240, 160, 48));
            CheckState(MapTileState.Failed, new SKColor(224, 82, 82));
            CheckState(MapTileState.Built, new SKColor(54, 151, 180));
            CheckState(MapTileState.None, new SKColor(61, 139, 253));
            picked.Color = Colors.Purple;
            using var repainted = ControlRendering.Render(map, 2);
            Assert.Equal(new SKColor(128, 0, 128), At(repainted, 14.5, 50.5, 2));

            var other = new TileMapModel();
            other.SetAvailable([first, second]);
            map.Model = other;
            using var land = ControlRendering.Render(map);
            Assert.Equal(new SKColor(81, 81, 81), At(land, 14.5, 50.5));
            model.SetState(first, MapTileState.Failed);
            using var afterOld = ControlRendering.Render(map);
            Assert.Equal(At(land, 14.5, 50.5), At(afterOld, 14.5, 50.5));

            window.Content = null;
            other.SetAvailable([first]);
            window.Content = map;
            window.UpdateLayout();
            using var afterAttach = ControlRendering.Render(map);
            Assert.Equal(new SKColor(41, 41, 41), At(afterAttach, 15.5, 50.5));
            Assert.Equal(new SKColor(81, 81, 81), At(afterAttach, 14.5, 50.5));

            SKColor At(SKBitmap frame, double lon, double lat, int scale = 1)
            {
                Point p = map.ToScreen(lon, lat);
                return frame.GetPixel((int)(p.X * scale), (int)(p.Y * scale));
            }

            void CheckState(MapTileState state, SKColor expected)
            {
                model.SetState(first, state);
                using var frame = ControlRendering.Render(map);
                Assert.Equal(expected, At(frame, 14.5, 50.5));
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
    public Task Street_ancestor_is_cropped_and_sources_are_disposed_per_attachment(bool dark) => fixture.Dispatch(async () =>
    {
        byte[] pixels = new byte[8 * 8 * 3];
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
                pixels[(y * 8 + x) * 3 + (y < 4 ? x < 4 ? 0 : 1 : 2)] = 255;
        using var parent = UiBitmaps.FromRgb(pixels, 8, 8, 24);
        var sources = new List<StreetSource>();
        var map = new TileMapView(() =>
        {
            var source = new StreetSource(parent);
            sources.Add(source);
            return source;
        }) { Model = new TileMapModel(), ShowStreetMap = true };
        var window = ControlRendering.Show(map, dark, 620, 580);
        try
        {
            Point left = map.ToScreen(-96.4, 61.4), right = map.ToScreen(96.4, 61.4), bottom = map.ToScreen(-96.4, -61.4);
            map.Model.SetAvailable(new[] { left, right, bottom }.SelectMany(p =>
            {
                TileCoordinate tile = map.TileAt(p)!.Value;
                return from y in Enumerable.Range(-3, 7)
                    from x in Enumerable.Range(-3, 7)
                    select new TileCoordinate(tile.Lat + y, tile.Lon + x);
            }));
            using var frame = ControlRendering.Render(map);
            Assert.Equal(SKColors.Red, At(left));
            Assert.Equal(SKColors.Lime, At(right));
            Assert.Equal(SKColors.Blue, At(bottom));
            StreetSource first = Assert.Single(sources);
            Assert.All(first.Wanted, tile => Assert.Equal(1, tile.Zoom));
            Assert.Equal(4, first.Wanted.Count);

            map.ShowStreetMap = false;
            Assert.Empty(first.Wanted);
            map.ShowStreetMap = true;
            first.Complete();
            first.Complete();
            Dispatcher.UIThread.RunJobs();
            window.Content = null;
            await UiWork.JoinAsync();
            Assert.True(first.Disposed);
            first.Complete();
            window.Content = map;
            window.UpdateLayout();
            using var reattached = ControlRendering.Render(map);
            Assert.Equal(2, sources.Count);
            Assert.Equal(SKColors.Red, reattached.GetPixel((int)left.X, (int)left.Y));

            sources[^1].Lookups.Clear();
            map.CenterOn(20, 20, 8000);
            using var zoomed = ControlRendering.Render(map);
            int ancestorLimit = TileMapView.StreetZoom(map.PixelsPerDegree * 360, 1) - 8;
            Assert.Contains(sources[^1].Lookups, tile => tile.Zoom == ancestorLimit);
            Assert.DoesNotContain(sources[^1].Lookups, tile => tile.Zoom < ancestorLimit);
            SKColor At(Point p) => frame.GetPixel((int)p.X, (int)p.Y);
        }
        finally
        {
            window.Close();
            await UiWork.JoinAsync();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Grid_labels_runways_preview_and_cities_appear_at_their_zoom_thresholds(bool dark) => fixture.Dispatch(() =>
    {
        var runway = new Runway("TEST", 50.15, 14.25, 50.15, 14.45);
        var map = new TileMapView
        {
            Runways = [runway],
            AirportPreview = new AirportZoomPreview([runway], SceneryBuildPreferences.AirportZoomOptions, 16),
            Cities = [new GlobalCity("Prague", "Prague", 50.55, 14.55, 1000000, 2, true)],
            ShowCities = false,
        };
        var window = ControlRendering.Show(map, dark, 1000, 900);
        try
        {
            map.CenterOn(50.15, 14.35, 5.9);
            using var decade = ControlRendering.Render(map);
            Point degree = map.ToScreen(14, 50.2);
            Assert.Equal(new SKColor(41, 41, 41), decade.GetPixel((int)degree.X, (int)degree.Y));
            map.CenterOn(50.15, 14.35, 6);
            using var grid = ControlRendering.Render(map);
            degree = map.ToScreen(14, 50.2);
            Assert.True(grid.GetPixel((int)Math.Round(degree.X), (int)degree.Y).Red > 41);

            map.CenterOn(50.15, 14.35, 40);
            int pink = 0;
            for (int i = 0; i < 12 && pink == 0; i++)
            {
                using var step = ControlRendering.Render(map);
                pink = ControlRendering.Count(step, new PixelRect(485, 435, 30, 30), c => c.Red > 75 && c.Blue > 65 && c.Green < c.Blue);
                Dispatcher.UIThread.RunJobs();
            }
            Assert.True(pink > 0);
            map.CenterOn(50.15, 14.35, 56);
            using var labels = ControlRendering.Render(map);
            Point corner = map.ToScreen(14, 51);
            Assert.True(ControlRendering.Count(labels, new PixelRect((int)corner.X + 4, (int)corner.Y + 3, 40, 18),
                c => c.Red > 120 && c.Red == c.Blue) > 10);
            Assert.NotEqual(SKColors.White, labels.GetPixel(500, 450));

            map.CenterOn(50.15, 14.35, 90);
            using var runways = ControlRendering.Render(map);
            Assert.Equal(SKColors.White, runways.GetPixel(500, 450));
            map.Runways = [];
            map.ShowCities = true;
            using var city = ControlRendering.Render(map);
            Point center = map.ToScreen(14.55, 50.55);
            Assert.NotEqual(SKColors.White, city.GetPixel(500, 450));
            Assert.Equal(SKColors.White, city.GetPixel((int)center.X, (int)center.Y));
            Assert.True(ControlRendering.Count(city, new PixelRect((int)center.X + 8, (int)center.Y - 10, 48, 20),
                c => c.Red > 180 && c.Green > 180) > 25);
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task City_labels_try_both_sides_and_count_the_dot_against_the_budget(bool dark) => fixture.Dispatch(() =>
    {
        var map = new TileMapView();
        var window = ControlRendering.Show(map, dark, 1000, 900);
        try
        {
            map.CenterOn(37, 15, 100);
            GlobalCity first = At("Álpha", new Point(250, 175));
            GlobalCity left = At("Brno", new Point(232, 175));
            GlobalCity skipped = At("Gamma", new Point(249, 175));
            var leftRegion = new PixelRect(160, 164, 64, 23);
            var rightRegion = new PixelRect(257, 164, 53, 23);
            var cityRegion = new PixelRect(160, 164, 150, 23);
            map.Cities = [first];
            using var rightOnly = ControlRendering.Render(map);
            int prior = ControlRendering.Count(rightOnly, leftRegion, IsWhite);
            Assert.True(ControlRendering.Count(rightOnly, rightRegion, IsWhite) > 15);

            map.Cities = [first, left];
            using var pair = ControlRendering.Render(map);
            Assert.True(ControlRendering.Count(pair, leftRegion, IsWhite) > prior + 12);
            int pairInk = ControlRendering.Count(pair, cityRegion, IsWhite);
            map.Cities = [first, left, skipped];
            using var crowd = ControlRendering.Render(map);
            Assert.Equal(pairInk, ControlRendering.Count(crowd, cityRegion, IsWhite));

            Point[] positions = Enumerable.Range(0, 201).Select(i => new Point(80.3 + i % 20 * 43, 31.4 + i / 20 * 67)).ToArray();
            map.Cities = positions.Select(point => At("I", point)).ToArray();
            using var budget = ControlRendering.Render(map);
            for (int i = 0; i < 200; i++)
                Assert.True(IsWhite(budget.GetPixel((int)positions[i].X, (int)positions[i].Y)));
            Assert.False(IsWhite(budget.GetPixel((int)positions[^1].X, (int)positions[^1].Y)));

            GlobalCity At(string text, Point point)
            {
                var (lon, lat) = map.ToGeo(point);
                return new GlobalCity(text, text, lat, lon, 12000, 2, false);
            }
            static bool IsWhite(SKColor pixel) => pixel.Red > 235 && pixel.Green > 235 && pixel.Blue > 235;
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Live_theme_changes_the_plain_palette_without_replacing_the_model(bool dark) => fixture.Dispatch(() =>
    {
        var model = new TileMapModel();
        var map = new TileMapView { Model = model };
        using var background = map.Bind(TileMapView.BackgroundProperty, map.GetResourceObservable("SolidBackgroundFillColorBaseBrush"));
        using var foreground = map.Bind(TileMapView.ForegroundProperty, map.GetResourceObservable("TextFillColorPrimaryBrush"));
        var window = ControlRendering.Show(map, dark, 800, 700);
        try
        {
            Assert.True(map.TryFindResource("SolidBackgroundFillColorBaseBrush", map.ActualThemeVariant, out object? original));
            Assert.Same(original, map.Background);
            using var first = ControlRendering.Render(map);
            window.RequestedThemeVariant = dark ? ThemeVariant.Light : ThemeVariant.Dark;
            window.UpdateLayout();
            using var switched = ControlRendering.Render(map);
            Assert.NotSame(original, map.Background);
            Assert.Same(model, map.Model);
            Assert.NotEqual(first.GetPixel(389, 345), switched.GetPixel(389, 345));
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public Task Overlapping_airport_textures_are_composited_once(bool dark, int scale) => fixture.Dispatch(() =>
    {
        var overlay = new AirportLayerProbe(scale);
        var window = ControlRendering.Show(overlay, dark, 120, 90);
        try
        {
            using var frame = ControlRendering.Render(overlay, scale);
            SKColor single = frame.GetPixel(20 * scale, 30 * scale);
            SKColor overlap = frame.GetPixel(50 * scale, 30 * scale);
            Assert.Equal(single, overlap);
            Assert.InRange(overlap.Red, (byte)112, (byte)117);
            Assert.Equal(SKColors.Black, frame.GetPixel(5 * scale, 30 * scale));
        }
        finally
        {
            window.Close();
        }
    });

    private sealed class AirportLayerProbe(int scaling) : Control
    {
        public override void Render(DrawingContext context)
        {
            base.Render(context);
            var rect = new Rect(Bounds.Size);
            context.DrawRectangle(Brushes.Black, null, rect);
            using var layer = TileMapView.RenderAirportTextures(rect.Size, scaling,
                [(new Rect(10, 15, 60, 40), Brushes.Red), (new Rect(40, 15, 60, 40), Brushes.Red)]);
            TileMapView.DrawAirportLayer(context, layer, rect);
        }
    }

    [Theory]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public Task Neighboring_street_tiles_share_the_same_device_pixel_boundary(double scale) => fixture.Dispatch(() =>
    {
        var map = new TileMapView();
        var window = ControlRendering.Show(map, false, 601, 581);
        try
        {
            Rect left = map.WorldRect(2, 3, 8, scale);
            Rect right = map.WorldRect(3, 3, 8, scale);
            Rect below = map.WorldRect(2, 4, 8, scale);
            Assert.Equal(left.Right, right.Left, 8);
            Assert.Equal(left.Bottom, below.Top, 8);
            Assert.Equal(Math.Round(right.Left * scale), right.Left * scale, 8);
            Assert.Equal(19, TileMapView.StreetZoom(256 * (1 << 16), 32));
            Assert.Equal(0, TileMapView.StreetZoom(80, 1));
        }
        finally
        {
            window.Close();
        }
    });

    private sealed class StreetSource(Bitmap parent) : IStreetMapTiles
    {
        public event EventHandler? TileLoaded;
        internal IReadOnlyList<StreetMapTile> Wanted { get; private set; } = [];
        internal HashSet<StreetMapTile> Lookups { get; } = [];
        internal bool Disposed { get; private set; }

        public Bitmap? TryGet(StreetMapTile tile)
        {
            Lookups.Add(tile);
            return tile.Zoom == 0 ? parent : null;
        }
        public void Want(IReadOnlyList<StreetMapTile> tiles) => Wanted = tiles;
        internal void Complete() => TileLoaded?.Invoke(this, EventArgs.Empty);
        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
