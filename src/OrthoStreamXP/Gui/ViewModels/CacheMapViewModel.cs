using System.Globalization;
using System.Windows.Input;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Gui;

/// <summary>One area on the cache map: where it is (in map units), its picture, and whether it is selected.</summary>
internal sealed class AreaTile(CacheArea area, double left, double top, double width, double height, Action<AreaTile> toggled) : ObservableObject
{
    private bool _selected;
    private Bitmap? _picture;

    public CacheArea Area { get; } = area;
    public double Left { get; } = left;
    public double Top { get; } = top;
    public double Width { get; } = width;
    public double Height { get; } = height;
    private ICommand? _toggle;

    public ICommand Toggle => _toggle ??= new RelayCommand(() =>
    {
        IsSelected = !IsSelected;
        toggled(this);
    });

    public Bitmap? Picture
    {
        get => _picture;
        set
        {
            Bitmap? previous = _picture;
            if (Set(ref _picture, value)) previous?.Dispose();
        }
    }

    public bool IsSelected
    {
        get => _selected;
        set => Set(ref _selected, value);
    }

    /// <summary>Not flown for a month: drawn faded, the first the cache limit removes.</summary>
    public bool IsOld => DateTime.UtcNow - Area.LastUsedUtc > TimeSpan.FromDays(30);

    public string ToolTip
    {
        get
        {
            string qualities = string.Join(", ", Area.BytesBySetup.OrderByDescending(b => b.Value).Select(b => $"{QualityName(b.Key)} {CacheInventory.FormatBytes(b.Value)}"));
            return $"{Area.Name} · {CacheInventory.FormatBytes(Area.Bytes)}\n{qualities}\nLast flown {Area.LastUsedUtc.ToLocalTime().ToString("d MMM yyyy", CultureInfo.CurrentCulture)}";
        }
    }

    internal static string QualityName(string setupFolder) =>
        CacheInventory.ParseSetupName(setupFolder)?.PresetTitle ?? setupFolder;
}

/// <summary>
/// The cache map on the Cache page: every cached 1° area where it is on the globe (longitudes narrowed by the cosine of
/// the latitude, as on a map), as a small picture made from its own textures; areas are selected by clicking them and
/// deleted together. The map is laid out in map units (<see cref="Unit"/> a degree of latitude); the view zooms it.
/// </summary>
internal sealed class CacheMapViewModel : ObservableObject
{
    /// <summary>Map units a degree of latitude.</summary>
    public const double Unit = 100;

    /// <summary>Degrees of map around the areas, so the outer ones are not at the edge.</summary>
    private const double Margin = 0.5;

    private const int PicturePixels = 96;
    private readonly CacheViewModel _owner;
    private IReadOnlyList<AreaTile> _tiles = [];
    private IReadOnlyList<CityLabel> _cities = [];
    private MapProjection? _projection;
    private Setup.GeoBounds _bounds;
    private double _width, _height, _zoom = 1, _placedZoom;
    private bool _confirming, _deleting, _hasOldTiles;
    private int _selectedCount;
    private int _version;
    private CancellationTokenSource? _painting;
    private readonly Lock _cacheGate = new();
    private readonly Lock _publishGate = new();
    private readonly Dictionary<string, byte[]> _pictures = new(StringComparer.Ordinal);
    private const int PictureLimit = 128;

    public CacheMapViewModel(CacheViewModel owner)
    {
        _owner = owner;
        AskDelete = new RelayCommand(() => Confirming = true, () => SelectedCount > 0 && !_owner.InUse && !_deleting);
        CancelDelete = new RelayCommand(() => Confirming = false);
        Delete = new AsyncRelayCommand(_ => DeleteAsync(), () => SelectedCount > 0 && !_owner.InUse && !_deleting);
        SelectOld = new RelayCommand(() =>
        {
            foreach (AreaTile tile in Tiles) tile.IsSelected = tile.IsOld;
            SelectionChanged();
        }, () => _hasOldTiles);
        ClearSelection = new RelayCommand(() =>
        {
            foreach (AreaTile tile in Tiles) tile.IsSelected = false;
            SelectionChanged();
        }, () => SelectedCount > 0);
    }

    public ICommand AskDelete { get; }
    public ICommand CancelDelete { get; }
    public ICommand Delete { get; }
    public ICommand SelectOld { get; }
    public ICommand ClearSelection { get; }

    public IReadOnlyList<AreaTile> Tiles
    {
        get => _tiles;
        private set
        {
            Set(ref _tiles, value);
            Raise(nameof(HasAreas));
        }
    }

    /// <summary>Where places are on the map, for its latitude and longitude lines.</summary>
    public MapProjection? Projection
    {
        get => _projection;
        private set => Set(ref _projection, value);
    }

    /// <summary>City names over the map, largest first where they would crowd; more of them as the map is zoomed in.</summary>
    public IReadOnlyList<CityLabel> CityLabels
    {
        get => _cities;
        private set => Set(ref _cities, value);
    }

    public bool HasAreas => Tiles.Count > 0;

    /// <summary>The scale the map is shown at (screen pixels a map unit): the city names are placed for it.</summary>
    public double Zoom
    {
        get => _zoom;
        set
        {
            if (!(value > 0) || value == _zoom) return;
            _zoom = value;
            if (Math.Abs(Math.Log2(_zoom / _placedZoom)) >= 0.3) PlaceCities();
        }
    }

    /// <summary>The map's size in map units.</summary>
    public double Width
    {
        get => _width;
        private set => Set(ref _width, value);
    }

    public double Height
    {
        get => _height;
        private set => Set(ref _height, value);
    }

    public int SelectedCount => _selectedCount;

    public string SelectionText => SelectedCount == 0
        ? $"{Tiles.Count} area(s) of 1° x 1°. Click areas to select them."
        : $"{SelectedCount} area(s) selected · {CacheInventory.FormatBytes(Tiles.Where(t => t.IsSelected).Sum(t => t.Area.Bytes))}";

    public string DeleteQuestion => $"Delete the textures of {SelectedCount} area(s) ({CacheInventory.FormatBytes(Tiles.Where(t => t.IsSelected).Sum(t => t.Area.Bytes))}), in every quality? They are downloaded again when you next fly there.";

    public bool Confirming
    {
        get => _confirming;
        private set => Set(ref _confirming, value);
    }

    /// <summary>Lays the areas out and starts making their pictures (in the background).</summary>
    public void Show(IReadOnlyList<CacheArea> areas, string cache)
    {
        int version = ++_version;
        _painting?.Cancel();
        IReadOnlyList<AreaTile> previous = Tiles;
        Confirming = false;
        if (areas.Count == 0)
        {
            (Tiles, CityLabels, Projection, Width, Height) = ([], [], null, 0, 0);
            foreach (AreaTile tile in previous) tile.Picture = null;
            SelectionChanged();
            return;
        }
        int south = areas.Min(a => a.Name.Lat), north = areas.Max(a => a.Name.Lat) + 1;
        int west = areas.Min(a => a.Name.Lon), east = areas.Max(a => a.Name.Lon) + 1;
        var map = new MapProjection(west - Margin, north + Margin, Unit, Math.Cos((south + north) / 2.0 * Math.PI / 180));
        var tiles = areas.Select(a => new AreaTile(a, map.X(a.Name.Lon), map.Y(a.Name.Lat + 1), map.DegreeWidth, map.Unit, _ => SelectionChanged())).ToList();
        _bounds = new Setup.GeoBounds(south - Margin, west - Margin, north + Margin, east + Margin);
        (Tiles, Projection, Width, Height) = (tiles, map, map.X(_bounds.East), map.Y(_bounds.South));
        foreach (AreaTile tile in previous) tile.Picture = null;
        PlaceCities();
        SelectionChanged();
        var painting = new CancellationTokenSource();
        _painting = painting;
        UiWork.Observe(() => PaintAsync(tiles, cache, version, painting), painting.Token);
    }

    /// <summary>
    /// Pictures the areas, four at a time, each shown as soon as it is ready. A picture is kept in the log folder's map\
    /// (named with the area's size, so it is made again when the area changes) and in memory while the window is open.
    /// </summary>
    private async Task PaintAsync(IReadOnlyList<AreaTile> tiles, string cache, int version, CancellationTokenSource painting)
    {
        string folder = Path.Join(cache, CacheInventory.LogsFolder, "map");
        try
        {
            await Parallel.ForEachAsync(tiles, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = painting.Token },
                async (tile, token) =>
                {
                    byte[]? png = Picture(cache, folder, tile.Area, token);
                    if (png is null) return;
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (version != _version || token.IsCancellationRequested) return;
                        using var stream = new MemoryStream(png, writable: false);
                        tile.Picture = new Bitmap(stream);
                    });
                }).ConfigureAwait(true);
        }
        finally
        {
            if (ReferenceEquals(_painting, painting)) _painting = null;
            painting.Dispose();
        }
    }

    public void StopBackgroundWork()
    {
        ++_version;
        _painting?.Cancel();
        var previous = Tiles;
        Tiles = [];
        foreach (AreaTile tile in previous) tile.Picture = null;
        lock (_cacheGate) _pictures.Clear();
    }

    /// <summary>
    /// Names the cities for the zoom shown: a label keeps its size on screen (about 6.5 px a letter at 11 px, on a small
    /// tag), so it covers less of the map as the map is zoomed in, and more fit; about one a 90 px square of the map.
    /// </summary>
    private void PlaceCities()
    {
        _placedZoom = _zoom;
        if (Projection is not { } map)
        {
            CityLabels = [];
            return;
        }
        double zoom = _zoom;
        int max = (int)Math.Clamp(Width * Height * zoom * zoom / 8000, 20, 300);
        CityLabels = Cities.Place(_bounds, (lat, lon) => new Point(map.X(lon), map.Y(lat)),
            name => new Size(Math.Max(1, (name.Length * 6.5 + 8) / zoom), Math.Max(1, 16 / zoom)), Width, Height, max);
    }

    private byte[]? Picture(string cache, string folder, CacheArea area, CancellationToken token)
    {
        string file = Path.Join(folder, $"{area.Name}-{area.Bytes}-v3.png");
        lock (_cacheGate)
            if (_pictures.TryGetValue(file, out byte[]? known)) return known;
        try
        {
            if (File.Exists(file))
            {
                byte[] encoded = File.ReadAllBytes(file);
                using var saved = SkiaSharp.SKBitmap.Decode(encoded);
                if (saved is { Width: PicturePixels, Height: PicturePixels }) return Remember(encoded);
            }
            token.ThrowIfCancellationRequested();
            if (CacheAreas.Picture(cache, area.Name, PicturePixels, token) is not { } bgra) return null;
            using var bitmap = new SkiaSharp.SKBitmap(PicturePixels, PicturePixels, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Opaque);
            for (int y = 0; y < PicturePixels; ++y)
                Marshal.Copy(bgra, y * PicturePixels * 4, bitmap.GetPixels() + y * bitmap.RowBytes, PicturePixels * 4);
            using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            if (data is null) return null;

            byte[] png = data.ToArray();
            lock (_publishGate)
            {
                token.ThrowIfCancellationRequested();
                Directory.CreateDirectory(folder);
                AtomicFile.Write(file, png);
                foreach (string older in Directory.EnumerateFiles(folder, $"{area.Name}-*.png"))
                    if (!string.Equals(older, file, StringComparison.Ordinal)) File.Delete(older);
            }
            return Remember(png);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            Log.Info($"Could not read or save the cache map picture for {area.Name}: {ex.Message}");
            return null;
        }

        byte[] Remember(byte[] bytes)
        {
            lock (_cacheGate)
            {
                if (token.IsCancellationRequested) return bytes;
                if (_pictures.Count >= PictureLimit) _pictures.Remove(_pictures.Keys.First());
                _pictures[file] = bytes;
                return bytes;
            }
        }
    }

    public void CheckAge()
    {
        bool old = Tiles.Any(t => t.IsOld);
        if (_hasOldTiles == old) return;
        _hasOldTiles = old;
        RelayCommand.Refresh();
    }

    private void SelectionChanged()
    {
        _selectedCount = Tiles.Count(t => t.IsSelected);
        CheckAge();
        Confirming = false;
        Raise(nameof(SelectedCount));
        Raise(nameof(SelectionText));
        Raise(nameof(DeleteQuestion));
        RelayCommand.Refresh();
    }

    private async Task DeleteAsync()
    {
        var areas = Tiles.Where(t => t.IsSelected).Select(t => t.Area.Name).ToHashSet();
        string cache = _owner.Root;
        _deleting = true;
        Confirming = false;
        RelayCommand.Refresh();
        try
        {
            long freed = await Task.Run(() =>
            {
                long bytes = CacheAreas.Delete(cache, areas);
                AreaUsage usage = AreaUsage.Load(cache);
                usage.Forget(areas);
                usage.Save();
                return bytes;
            }).ConfigureAwait(true);
            Log.Info($"Deleted {areas.Count} area(s) from the cache ({string.Join(", ", areas)}): {CacheInventory.FormatBytes(freed)} freed");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _owner.ShowError($"Some areas could not be deleted completely: {ex.Message}");
        }
        finally
        {
            _deleting = false;
        }
        await _owner.RescanAsync().ConfigureAwait(true);
    }
}
