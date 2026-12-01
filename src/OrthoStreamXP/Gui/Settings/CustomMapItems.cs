using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Windows.Input;
using System.Windows.Media;
using OrthoGlobalXP.Geo;
using OrthoStreamXP.Textures;

namespace OrthoStreamXP.Gui;

/// <summary>One user-defined map source row in Settings > Pictures and download.</summary>
internal sealed class CustomSourceRow : ObservableObject
{
    private bool _isTesting;
    private string? _testStatus;
    private bool _testOk;

    public CustomSourceRow(CustomMapSource source, Action<CustomSourceRow> remove)
    {
        Source = source;
        TestCommand = new RelayCommand(() => _ = TestAsync(), () => !IsTesting);
        RemoveCommand = new RelayCommand(() => remove(this), () => !IsTesting);
    }

    public CustomMapSource Source { get; }
    public string Name => Source.Name;
    public string UrlTemplate => Source.UrlTemplate;

    public ICommand TestCommand { get; }
    public ICommand RemoveCommand { get; }

    public bool IsTesting
    {
        get => _isTesting;
        private set
        {
            if (!Set(ref _isTesting, value)) return;
            Raise(nameof(TestButtonText));
            RelayCommand.Refresh();
        }
    }

    public string TestButtonText => IsTesting ? "Testing…" : "Test source";

    public string? TestStatus
    {
        get => _testStatus;
        private set => Set(ref _testStatus, value);
    }

    public bool TestOk
    {
        get => _testOk;
        private set => Set(ref _testOk, value);
    }

    private async Task TestAsync()
    {
        IsTesting = true;
        TestOk = false;
        TestStatus = "Requesting sample tile…";
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler
            {
                ConnectTimeout = TimeSpan.FromSeconds(8),
                UseProxy = false,
                AutomaticDecompression = DecompressionMethods.None,
            })
            { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("orthostreamxp/0.2");

            // Sample tile in central London at zoom 14 where global satellite providers have coverage.
            var (x, y) = Tiles.LatLonToTile(51.50, -0.12, 14);
            string url = TileSource.Url(UrlTemplate, x, y, 14, 0);
            long started = Stopwatch.GetTimestamp();
            using HttpResponseMessage response = await http.GetAsync(url).ConfigureAwait(true);
            response.EnsureSuccessStatusCode();
            byte[] bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(true);
            Images.CheckTile(bytes);
            double seconds = Stopwatch.GetElapsedTime(started).TotalSeconds;
            TestOk = true;
            TestStatus = string.Create(CultureInfo.CurrentCulture, $"OK — valid image tile ({bytes.Length / 1024.0:0.0} KB in {seconds:0.00} s).");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or UriFormatException)
        {
            TestOk = false;
            TestStatus = $"Failed: {ex.Message}";
        }
        finally
        {
            IsTesting = false;
        }
    }
}

/// <summary>One prioritised layer row in the Hybrid Map Editor.</summary>
internal sealed class HybridLayerRow : ObservableObject
{
    private readonly Action _onChanged;
    private readonly HashSet<TileCoordinate> _tiles;
    private string _name;
    private string _colorHex;
    private bool _isVisible;
    private bool _isActive;
    private IReadOnlyList<Choice> _choices = [];
    private Choice? _selectedProvider;

    public HybridLayerRow(
        HybridLayer layer,
        IReadOnlyList<Choice> choices,
        Action onChanged,
        Action<HybridLayerRow> select,
        Action<HybridLayerRow, int> move,
        Action<HybridLayerRow> frame,
        Action<HybridLayerRow> clear,
        Action<HybridLayerRow> remove)
    {
        _name = layer.Name;
        _colorHex = layer.ColorHex;
        _isVisible = layer.IsVisible;
        _tiles = new HashSet<TileCoordinate>(layer.Tiles);
        _onChanged = onChanged;

        SelectCommand = new RelayCommand(() => select(this));
        CycleColorCommand = new RelayCommand(CycleColor);
        ToggleVisibleCommand = new RelayCommand(() => IsVisible = !IsVisible);
        MoveUpCommand = new RelayCommand(() => move(this, -1));
        MoveDownCommand = new RelayCommand(() => move(this, 1));
        FrameCommand = new RelayCommand(() => frame(this), () => _tiles.Count > 0);
        ClearCommand = new RelayCommand(() => clear(this), () => _tiles.Count > 0);
        RemoveCommand = new RelayCommand(() => remove(this));

        UpdateChoices(choices, layer.Providers);
    }

    public ICommand SelectCommand { get; }
    public ICommand CycleColorCommand { get; }
    public ICommand ToggleVisibleCommand { get; }
    public ICommand MoveUpCommand { get; }
    public ICommand MoveDownCommand { get; }
    public ICommand FrameCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand RemoveCommand { get; }

    public IReadOnlySet<TileCoordinate> Tiles => _tiles;

    public string Name
    {
        get => _name;
        set
        {
            string clean = CustomMapSources.SanitizeLayerName(value);
            if (!Set(ref _name, clean)) return;
            _onChanged();
        }
    }

    public string ColorHex
    {
        get => _colorHex;
        private set
        {
            if (!Set(ref _colorHex, value)) return;
            Raise(nameof(SwatchColor));
            Raise(nameof(SwatchBrush));
            _onChanged();
        }
    }

    public Color SwatchColor => (Color)ColorConverter.ConvertFromString(_colorHex);
    public Brush SwatchBrush => new SolidColorBrush(SwatchColor);

    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (!Set(ref _isVisible, value)) return;
            Raise(nameof(EyeGlyph));
            _onChanged();
        }
    }

    public string EyeGlyph => IsVisible ? "\uE7B3" : "\uED1A";

    public bool IsActive
    {
        get => _isActive;
        set => Set(ref _isActive, value);
    }

    public int TileCount => _tiles.Count;

    public string TileCountText => _tiles.Count switch
    {
        0 => "No tiles yet — pick a region or draw on the map",
        1 => "1 tile (1° × 1°)",
        int n => string.Create(CultureInfo.InvariantCulture, $"{n:N0} tiles"),
    };

    public IReadOnlyList<Choice> Choices
    {
        get => _choices;
        private set => Set(ref _choices, value);
    }

    public Choice? SelectedProvider
    {
        get => _selectedProvider;
        set
        {
            if (value is null || Equals(_selectedProvider, value)) return;
            _selectedProvider = value;
            Raise();
            _onChanged();
        }
    }

    public bool EditTiles(IEnumerable<TileCoordinate> tiles, bool isAdd, bool isToggleSingle)
    {
        bool changed = false;
        if (isToggleSingle)
        {
            foreach (TileCoordinate t in tiles)
            {
                if (!_tiles.Remove(t)) _tiles.Add(t);
                changed = true;
            }
        }
        else if (isAdd)
        {
            foreach (TileCoordinate t in tiles)
                if (_tiles.Add(t)) changed = true;
        }
        else
        {
            foreach (TileCoordinate t in tiles)
                if (_tiles.Remove(t)) changed = true;
        }

        if (changed) NotifyTilesChanged();
        return changed;
    }

    public void ClearTiles()
    {
        if (_tiles.Count == 0) return;
        _tiles.Clear();
        NotifyTilesChanged();
    }

    public HybridLayer ToModel() =>
        new(Name, ColorHex, IsVisible, SelectedProvider?.Value ?? "bing,esri", new HashSet<TileCoordinate>(_tiles));

    public void UpdateChoices(IReadOnlyList<Choice> baseChoices, string? preferredValue = null)
    {
        string target = preferredValue ?? _selectedProvider?.Value ?? "bing,esri";
        List<Choice> list = [.. baseChoices];
        if (!list.Any(c => string.Equals(c.Value, target, StringComparison.OrdinalIgnoreCase)))
            list.Add(new Choice(target, target));
        Choices = list;
        _selectedProvider = Choices.FirstOrDefault(c => string.Equals(c.Value, target, StringComparison.OrdinalIgnoreCase)) ?? Choices[0];
        Raise(nameof(SelectedProvider));
    }

    private void CycleColor()
    {
        int idx = Array.FindIndex(CustomMapSources.DefaultPalette, c => string.Equals(c, _colorHex, StringComparison.OrdinalIgnoreCase));
        ColorHex = CustomMapSources.DefaultPalette[(idx + 1) % CustomMapSources.DefaultPalette.Length];
    }

    private void NotifyTilesChanged()
    {
        Raise(nameof(TileCount));
        Raise(nameof(TileCountText));
        RelayCommand.Refresh();
    }
}