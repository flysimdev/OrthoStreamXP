using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OrthoStreamXP.Setup;
using OrthoStreamXP.Textures;
using SkiaSharp;

namespace OrthoStreamXP.Gui;

internal sealed class ImageryTextureMap : FrameworkElement
{
    public static Brush ReplacementColour => Brushes.OrangeRed;
    public static Brush CloudColour => Brushes.DeepSkyBlue;
    public static Brush ManualColour => Brushes.SpringGreen;
    private static readonly Pen ReplacementOutline = Outline(ReplacementColour);
    private static readonly Pen CloudOutline = Outline(CloudColour);
    private static readonly Pen ManualOutline = Outline(ManualColour);
    private static readonly Pen SelectionOutline = Outline(Brushes.White, DashStyles.Dash);
    private sealed record Tile(CachedImageryTexture Texture, Rect Bounds);
    private Tile[] _tiles = [];
    private readonly Dictionary<string, (long Stamp, int Footprints, int Mip, BitmapSource Image)> _images = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<TextureName> _selected = [];
    private IReadOnlyDictionary<TextureName, BitmapSource> _previews = new Dictionary<TextureName, BitmapSource>();
    private readonly Dictionary<TextureName, GeometryGroup> _coverage = [];
    private readonly HashSet<AreaName> _coveredAreas = [];
    private Point _center;
    private double _scale;
    private Point? _drag;
    private Point _dragCenter;
    private bool _moved, _loading, _loadingCoverage;
    private int _revision;
    private ImageryEdits _shownEdits = ImageryEdits.Replacement | ImageryEdits.Cloud | ImageryEdits.Manual;

    public event Action? SelectionChanged;
    public event Action? ViewChanged;
    public MountSettings? Settings { get; set; }
    public IReadOnlyList<CachedImageryTexture> Selected =>
        [.. _tiles.Where(tile => _selected.Contains(tile.Texture.Name)).Select(tile => tile.Texture)];

    public CachedImageryTexture[] VisibleTextures(IReadOnlySet<AreaName>? areas,
        Func<CachedImageryTexture, bool>? neighbors = null)
    {
        var viewport = new Rect(RenderSize);
        return [.. _tiles.Where(tile => Screen(tile.Bounds).IntersectsWith(viewport) &&
                (neighbors is not null ? !_selected.Contains(tile.Texture.Name) && neighbors(tile.Texture)
                    : areas is null ? _selected.Contains(tile.Texture.Name) : areas.Contains(AreaName.Of(tile.Texture.Name))))
            .OrderBy(tile => (tile.Bounds.TopLeft + new Vector(tile.Bounds.Width / 2, tile.Bounds.Height / 2) - _center).LengthSquared)
            .Select(tile => tile.Texture)];
    }

    public Task<Dictionary<TextureName, BitmapSource>> RenderPreviewAsync(
        (TextureName Name, PreparedImageryPreview Image)[] images, ImageryChoice choice)
    {
        var byName = images.ToDictionary(image => image.Name, image => image.Image);
        var jobs = _tiles.Where(tile => byName.ContainsKey(tile.Texture.Name))
            .Select(tile => (tile.Texture.Name, tile.Bounds, Image: byName[tile.Texture.Name],
                Footprint: _coverage.TryGetValue(tile.Texture.Name, out var group)
                    ? group.Children.Cast<StreamGeometry>().ToArray() : []))
            .ToArray();
        return Task.Run(() => jobs.ToDictionary(job => job.Name, job =>
        {
            byte[] rgb = job.Image.Render(choice);
            int size = job.Image.Size;
            Sharpening.Apply(rgb, size, size, 1, Sharpening.StrengthFor(job.Name.Zoom));
            BitmapSource bitmap = job.Footprint.Length == 0
                ? BitmapSource.Create(size, size, 96, 96, PixelFormats.Rgb24, null, rgb, size * 3)
                : MaskedThumbnail(rgb, size, job.Bounds, job.Footprint);
            bitmap.Freeze();
            return bitmap;
        }));
    }

    public void ShowPreview(IReadOnlyDictionary<TextureName, BitmapSource>? images)
    {
        _previews = images ?? new Dictionary<TextureName, BitmapSource>();
        InvalidateVisual();
    }

    public void ShowEdits(ImageryEdits edits, bool shown)
    {
        _shownEdits = shown ? _shownEdits | edits : _shownEdits & ~edits;
        InvalidateVisual();
    }

    public bool CanSelectAll(IReadOnlySet<AreaName> areas) =>
        !SelectAllTargets(areas).ToHashSet().SetEquals(_selected);

    public void SelectAll(IReadOnlySet<AreaName> areas)
    {
        _selected.Clear();
        _selected.UnionWith(SelectAllTargets(areas));
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    private IEnumerable<TextureName> SelectAllTargets(IReadOnlySet<AreaName> areas) =>
        _tiles.Select(tile => tile.Texture.Name).Where(name => areas.Count == 0 || areas.Contains(AreaName.Of(name)));

    public void ShowTextures(CachedImageryTexture[] textures, IReadOnlySet<AreaName>? focus = null)
    {
        _tiles = [.. textures.Select(texture =>
        {
            double world = Math.ScaleB(1, texture.Name.Zoom);
            double side = Tiles.TextureSpan / world;
            return new Tile(texture, new Rect(texture.Name.Col / world, texture.Name.Row / world, side, side));
        })];
        var current = textures.ToDictionary(texture => texture.Path, texture => texture.Stamp, StringComparer.OrdinalIgnoreCase);
        foreach (string path in _images.Keys.ToArray())
            if (!current.TryGetValue(path, out long stamp) || stamp != _images[path].Stamp)
                _images.Remove(path);
        _revision++;
        if (focus is not null || _scale == 0)
        {
            Rect bounds = Rect.Empty;
            foreach (Tile tile in _tiles.Where(tile => focus is not { Count: > 0 } || focus.Contains(AreaName.Of(tile.Texture.Name))))
                bounds.Union(tile.Bounds);
            if (bounds.IsEmpty)
                foreach (Tile tile in _tiles) bounds.Union(tile.Bounds);
            if (!bounds.IsEmpty)
            {
                _center = new(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
                _scale = Math.Min(650 / bounds.Width, 520 / bounds.Height) * 0.9;
            }
        }
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var viewport = new Rect(RenderSize);
        dc.DrawRectangle(Brushes.Black, null, viewport);
        if (_scale <= 0) return;
        dc.PushClip(new RectangleGeometry(viewport));
        var visible = new List<(Tile Tile, int Mip)>();
        var updates = new List<(Tile Tile, int Mip)>();
        var areas = new HashSet<AreaName>();
        foreach (Tile tile in _tiles)
        {
            Rect screen = Screen(tile.Bounds);
            if (!screen.IntersectsWith(viewport)) continue;
            int mip = ThumbnailMip(tile.Texture, screen.Width);
            areas.Add(AreaName.Of(tile.Texture.Name));
            if (_previews.TryGetValue(tile.Texture.Name, out var preview))
                dc.DrawImage(preview, screen);
            else if (_images.TryGetValue(tile.Texture.Path, out var image))
            {
                dc.DrawImage(image.Image, screen);
                if (mip < image.Mip || _coverage.TryGetValue(tile.Texture.Name, out var group) && image.Footprints != group.Children.Count)
                    updates.Add((tile, Math.Min(mip, image.Mip)));
            }
            else
            {
                dc.DrawRectangle(Brushes.DarkSlateGray, null, screen);
                visible.Add((tile, mip));
            }
        }
        foreach (Tile tile in _tiles)
        {
            bool selected = _selected.Contains(tile.Texture.Name);
            ImageryEdits edits = tile.Texture.Edits & _shownEdits;
            if (!selected && edits == ImageryEdits.None) continue;
            Rect screen = Screen(tile.Bounds);
            if (!screen.IntersectsWith(viewport)) continue;
            if ((edits & ImageryEdits.Manual) != 0) dc.DrawRectangle(null, ManualOutline, screen);
            else
            {
                if ((edits & ImageryEdits.Replacement) != 0) dc.DrawRectangle(null, ReplacementOutline, screen);
                if ((edits & ImageryEdits.Cloud) != 0)
                    dc.DrawRectangle(null, CloudOutline, (edits & ImageryEdits.Replacement) != 0 ? Inset(screen, 2) : screen);
            }
            if (selected) dc.DrawRectangle(null, SelectionOutline, Inset(screen, 4));
        }
        DrawCities(dc);
        dc.Pop();
        if (!_loadingCoverage && areas.Count <= 32 && Settings is { } settings)
        {
            var pending = areas.Where(area => !_coveredAreas.Contains(area)).Take(2).ToArray();
            if (pending.Length > 0) _ = LoadCoverageAsync(settings, pending);
        }
        if (!_loading && (visible.Count > 0 || updates.Count > 0))
        {
            bool trimAll = _images.Count >= 4096;
            foreach (Tile tile in _tiles)
                if (_images.TryGetValue(tile.Texture.Path, out var cached) && (trimAll || cached.Image.PixelWidth > 128)
                    && !Screen(tile.Bounds).IntersectsWith(viewport))
                    _images.Remove(tile.Texture.Path);
            bool missing = visible.Count > 0;
            _ = LoadAsync((missing ? visible : updates).Take(missing ? 160 : 48).ToArray(), _revision, masked: !missing);
        }
    }

    private static Pen Outline(Brush colour, DashStyle? dash = null)
    {
        var pen = new Pen(colour, 2);
        if (dash is not null) pen.DashStyle = dash;
        pen.Freeze();
        return pen;
    }

    private static Rect Inset(Rect rect, double amount)
    {
        double inset = Math.Min(amount, Math.Min(rect.Width, rect.Height) / 4);
        rect.Inflate(-inset, -inset);
        return rect;
    }

    private async Task LoadCoverageAsync(MountSettings settings, AreaName[] areas)
    {
        _loadingCoverage = true;
        try
        {
            var coverage = await Task.Run(() => areas.Select(area =>
            {
                try { return ImageryCoverage.Read(settings, area); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                    or InvalidOperationException or ArgumentException or IndexOutOfRangeException or OverflowException)
                {
                    Log.Detail($"Could not read the scenery footprint for {area}: {ex.Message}");
                    return new Dictionary<TextureName, StreamGeometry>();
                }
            }).ToArray());
            _coveredAreas.UnionWith(areas);
            foreach (var area in coverage)
                foreach (var (name, geometry) in area)
                {
                    if (!_coverage.TryGetValue(name, out var group))
                        _coverage.Add(name, group = new GeometryGroup { FillRule = FillRule.Nonzero });
                    group.Children.Add(geometry);
                }
        }
        finally
        {
            _loadingCoverage = false;
            InvalidateVisual();
        }
    }

    private async Task LoadAsync((Tile Tile, int Mip)[] tiles, int revision, bool masked)
    {
        _loading = true;
        try
        {
            var jobs = tiles.Select(job => (job.Tile, job.Mip, Footprint: masked && _coverage.TryGetValue(job.Tile.Texture.Name, out var group)
                ? group.Children.Cast<StreamGeometry>().ToArray() : [])).ToArray();
            var images = await Task.Run(() => jobs.Select(job =>
                (job.Tile.Texture.Path, job.Tile.Texture.Stamp, Footprints: job.Footprint.Length, job.Mip,
                    Image: Thumbnail(job.Tile, job.Footprint, job.Mip))).ToArray());
            if (revision == _revision)
                foreach (var (path, stamp, footprints, mip, image) in images)
                    _images[path] = (stamp, footprints, mip, image);
        }
        finally
        {
            _loading = false;
            InvalidateVisual();
        }
    }

    private static int ThumbnailMip(CachedImageryTexture texture, double screenWidth)
    {
        int side = screenWidth > 128 ? 512 : 128;
        return Math.Clamp((int)Math.Log2(texture.Layout.Size / (double)side), texture.FirstMip, texture.Layout.Levels - 1);
    }

    private static BitmapSource Thumbnail(Tile tile, StreamGeometry[] footprint, int mip)
    {
        var texture = tile.Texture;
        int side = texture.Layout.SizeOf(mip);
        byte[] rgb;
        try { rgb = texture.ReadRgb(mip); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            side = 1;
            rgb = [45, 54, 53];
        }
        var image = footprint.Length == 0 || side == 1
            ? BitmapSource.Create(side, side, 96, 96, PixelFormats.Rgb24, null, rgb, side * 3)
            : MaskedThumbnail(rgb, side, tile.Bounds, footprint);
        image.Freeze();
        return image;
    }

    private static BitmapSource MaskedThumbnail(byte[] rgb, int side, Rect bounds, StreamGeometry[] footprint)
    {
        // Rasterize the actual DSF triangles once. Panning and zooming then draw ordinary bitmaps.
        using var bitmap = new SKBitmap(side, side, SKColorType.Alpha8, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var outline = new SKPathBuilder { FillType = SKPathFillType.Winding };
        canvas.Clear(SKColors.Transparent);
        foreach (var geometry in footprint)
        {
            foreach (PathFigure figure in geometry.GetFlattenedPathGeometry(1e-10, ToleranceType.Absolute).Figures)
            {
                outline.MoveTo(At(figure.StartPoint));
                foreach (PathSegment segment in figure.Segments)
                {
                    if (segment is LineSegment line) outline.LineTo(At(line.Point));
                    else if (segment is PolyLineSegment polyline)
                        foreach (Point point in polyline.Points) outline.LineTo(At(point));
                }
                outline.Close();
            }
        }
        using SKPath path = outline.Detach();
        canvas.DrawPath(path, paint);
        Span<byte> alpha = bitmap.GetPixelSpan();
        byte[] bgra = new byte[side * side * 4];
        for (int y = 0; y < side; y++)
        for (int x = 0; x < side; x++)
        {
            int pixel = y * side + x;
            bgra[pixel * 4] = rgb[pixel * 3 + 2];
            bgra[pixel * 4 + 1] = rgb[pixel * 3 + 1];
            bgra[pixel * 4 + 2] = rgb[pixel * 3];
            bgra[pixel * 4 + 3] = alpha[y * bitmap.RowBytes + x];
        }
        return BitmapSource.Create(side, side, 96, 96, PixelFormats.Bgra32, null, bgra, side * 4);

        SKPoint At(Point p) => new((float)((p.X - bounds.X) / bounds.Width * side), (float)((p.Y - bounds.Y) / bounds.Height * side));
    }

    private void DrawCities(DrawingContext dc)
    {
        Point top = World(new Point());
        Point bottom = World(new Point(ActualWidth, ActualHeight));
        var bounds = new GeoBounds(Lat(bottom.Y), 360 * top.X - 180, Lat(top.Y), 360 * bottom.X - 180);
        FormattedText Text(string name) => new(name, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), 11, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        Point At(double lat, double lon)
        {
            double y = (1 - Math.Asinh(Math.Tan(lat * Math.PI / 180)) / Math.PI) / 2;
            return Screen(new Rect((lon + 180) / 360, y, 0, 0)).TopLeft;
        }
        foreach (CityLabel label in Cities.Place(bounds, At, name => new Size(Text(name).Width + 4, Text(name).Height), ActualWidth, ActualHeight))
        {
            var text = Text(label.Name);
            var point = new Point(label.X + 4, label.Y - text.Height / 2);
            dc.DrawRectangle(Brushes.Black, null, new Rect(point, new Size(text.Width + 3, text.Height)));
            dc.DrawEllipse(Brushes.White, null, new Point(label.X, label.Y), 2, 2);
            dc.DrawText(text, point);
        }
        static double Lat(double y) => Math.Atan(Math.Sinh(Math.PI * (1 - 2 * y))) * 180 / Math.PI;
    }

    private Rect Screen(Rect r) => new((r.X - _center.X) * _scale + ActualWidth / 2,
        (r.Y - _center.Y) * _scale + ActualHeight / 2, r.Width * _scale, r.Height * _scale);

    private Point World(Point p) => new(_center.X + (p.X - ActualWidth / 2) / _scale, _center.Y + (p.Y - ActualHeight / 2) / _scale);

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (_scale <= 0) return;
        Point point = e.GetPosition(this);
        Point before = World(point);
        _scale = Math.Clamp(_scale * Math.Pow(1.25, e.Delta / 120.0), 400, 150_000_000);
        _center += before - World(point);
        InvalidateVisual();
        ViewChanged?.Invoke();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (_scale <= 0) return;
        _drag = e.GetPosition(this);
        _dragCenter = _center;
        _moved = false;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_drag is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
        Vector distance = e.GetPosition(this) - start;
        if (!_moved && distance.Length < 4) return;
        _moved = true;
        _center = _dragCenter - distance / _scale;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_drag is null) return;
        _drag = null;
        ReleaseMouseCapture();
        if (!_moved)
        {
            Point point = World(e.GetPosition(this));
            Tile? hit = _tiles.LastOrDefault(tile => tile.Bounds.Contains(point) &&
                (!_coverage.TryGetValue(tile.Texture.Name, out var footprint) ||
                    footprint.FillContains(point, 1e-10, ToleranceType.Absolute)));
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) _selected.Clear();
            if (hit is not null && !_selected.Add(hit.Texture.Name)) _selected.Remove(hit.Texture.Name);
            InvalidateVisual();
            SelectionChanged?.Invoke();
        }
        else ViewChanged?.Invoke();
        e.Handled = true;
    }
}
