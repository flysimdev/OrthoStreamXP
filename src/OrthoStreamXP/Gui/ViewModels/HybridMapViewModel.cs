using System.Collections.ObjectModel;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using OrthoGlobalXP.Geo;
using OrthoGlobalXP.Regions;
using OrthoGlobalXP.Scenery;
using OrthoStreamXP.Setup;
using GlobalCity = OrthoGlobalXP.Regions.City;

namespace OrthoStreamXP.Gui;

/// <summary>
/// The dedicated Hybrid Map Editor page: prioritised provider layers painted by Natural Earth regions or
/// manual 1° tile drawing over the world map.
/// </summary>
internal sealed class HybridMapViewModel : ObservableObject, IPage
{
    private const string ShareCodePrefix = "OSXP-HYBRID-1:";
    private const int MaxHistory = 50;

    private static readonly IReadOnlyList<Choice> BuiltInLayerProviders =
    [
        new Choice("Bing, then Esri", "bing,esri"),
        new Choice("Bing only", "bing"),
        new Choice("Esri (ArcGIS)", "esri"),
        new Choice("Geoportal (Poland)", "geoportal"),
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly MainViewModel _main;
    private readonly List<HistorySnapshot> _undoStack = [];
    private readonly List<HistorySnapshot> _redoStack = [];
    private HistorySnapshot? _committedSnapshot;
    private string? _lastSavedOverrides;
    private bool _initialized;
    private bool _restoringHistory;

    private SettingsDocument _document = SettingsDocument.Load(SettingsDocument.DefaultPath);
    private string? _loadedXPlane;
    private bool _loadingScenery;

    private IReadOnlyList<Choice> _layerProviders = BuiltInLayerProviders;
    private IReadOnlyList<MapColorLayer> _colorLayers = [];
    private HybridLayerRow? _activeLayer;
    private MapToolMode _toolMode = MapToolMode.Navigate;
    private bool _showStreetMap = true;
    private bool _showCities = true;
    private bool _showGlobalTint = true;
    private bool _isImportingCode;
    private string _shareCodeInput = "";
    private string _hoverText = "";
    private string _globalFallbackText = "Bing, then Esri";
    private string? _saveError;
    private string _toastText = "";
    private bool _showToast;
    private readonly System.Windows.Threading.DispatcherTimer _toastTimer = new();

    public HybridMapViewModel(MainViewModel main)
    {
        _main = main;
        Regions = new RegionSearch(RegionCatalog.All);

        AddLayerCommand = new RelayCommand(AddNewLayer, () => CanEdit);
        AddRegionToLayerCommand = new RelayCommand(() => ApplyRegionToActiveLayer(true), () => CanEdit && Regions.Selected is not null);
        RemoveRegionFromLayerCommand = new RelayCommand(() => ApplyRegionToActiveLayer(false), () => CanEdit && Regions.Selected is not null && ActiveLayer is { TileCount: > 0 });
        StopStreamingCommand = new RelayCommand(() => _ = _main.Mount.StopAsync(), () => _main.Mount.IsRunning);
        OpenSettingsSourcesCommand = new RelayCommand(() =>
        {
            _main.Settings.Tab = SettingsViewModel.PicturesTab;
            _main.Show(_main.Settings);
        });

        UndoCommand = new RelayCommand(Undo, () => CanUndo);
        RedoCommand = new RelayCommand(Redo, () => CanRedo);

        ExportJsonCommand = new RelayCommand(ExportJson);
        ImportJsonCommand = new RelayCommand(ImportJson, () => CanEdit);
        CopyShareCodeCommand = new RelayCommand(CopyShareCode);
        BeginImportCodeCommand = new RelayCommand(() =>
        {
            ShareCodeInput = "";
            SaveError = null;
            IsImportingCode = true;
        }, () => CanEdit && !IsImportingCode);
        CancelImportCodeCommand = new RelayCommand(() =>
        {
            IsImportingCode = false;
            ShareCodeInput = "";
        });
        ConfirmImportCodeCommand = new RelayCommand(ConfirmImportCode, () => CanEdit && !string.IsNullOrWhiteSpace(ShareCodeInput));

        SetNavigateToolCommand = new RelayCommand(() => ToolMode = MapToolMode.Navigate);
        SetPaintToolCommand = new RelayCommand(() => ToolMode = MapToolMode.PaintBox);
        SetEraseToolCommand = new RelayCommand(() => ToolMode = MapToolMode.EraseBox);

        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ShowToast = false;
        };
        _main.Mount.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(MountController.State)) return;
            Raise(nameof(CanEdit));
            Raise(nameof(IsLocked));
            Raise(nameof(LockedText));
            Raise(nameof(CanUndo));
            Raise(nameof(CanRedo));
            RelayCommand.Refresh();
        };
    }

    public event EventHandler<MapFrame>? FrameRequested;

    public TileMapModel Map { get; } = new();
    public RegionSearch Regions { get; }
    public IReadOnlyList<GlobalCity> Cities { get; } = CityCatalog.All;
    public ObservableCollection<HybridLayerRow> Layers { get; } = [];

    public ICommand AddLayerCommand { get; }
    public ICommand AddRegionToLayerCommand { get; }
    public ICommand RemoveRegionFromLayerCommand { get; }
    public ICommand StopStreamingCommand { get; }
    public ICommand OpenSettingsSourcesCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand RedoCommand { get; }
    public ICommand ExportJsonCommand { get; }
    public ICommand ImportJsonCommand { get; }
    public ICommand CopyShareCodeCommand { get; }
    public ICommand BeginImportCodeCommand { get; }
    public ICommand CancelImportCodeCommand { get; }
    public ICommand ConfirmImportCodeCommand { get; }
    public ICommand SetNavigateToolCommand { get; }
    public ICommand SetPaintToolCommand { get; }
    public ICommand SetEraseToolCommand { get; }

    public IReadOnlyList<MapColorLayer> ColorLayers
    {
        get => _colorLayers;
        private set => Set(ref _colorLayers, value);
    }

    public HybridLayerRow? ActiveLayer
    {
        get => _activeLayer;
        set
        {
            if (_activeLayer == value) return;
            if (_activeLayer is not null) _activeLayer.IsActive = false;
            _activeLayer = value;
            if (_activeLayer is not null) _activeLayer.IsActive = true;
            Raise();
            Raise(nameof(HasActiveLayer));
            Raise(nameof(ActiveLayerStatus));
            RebuildColorLayers();
            RelayCommand.Refresh();
        }
    }

    public bool HasActiveLayer => _activeLayer is not null;

    public string ActiveLayerStatus => _activeLayer is { } active
        ? $"Editing: {active.Name} ({active.SelectedProvider?.Label ?? "Default"}) · {active.TileCountText}"
        : "Select or create a layer on the left to add regions or paint 1° tiles.";

    public MapToolMode ToolMode
    {
        get => _toolMode;
        set
        {
            if (!Set(ref _toolMode, value)) return;
            Raise(nameof(IsNavigateMode));
            Raise(nameof(IsPaintMode));
            Raise(nameof(IsEraseMode));
        }
    }

    public bool IsNavigateMode => ToolMode == MapToolMode.Navigate;
    public bool IsPaintMode => ToolMode == MapToolMode.PaintBox;
    public bool IsEraseMode => ToolMode == MapToolMode.EraseBox;

    public bool ShowStreetMap
    {
        get => _showStreetMap;
        set => Set(ref _showStreetMap, value);
    }

    public bool ShowCities
    {
        get => _showCities;
        set => Set(ref _showCities, value);
    }

    public bool ShowGlobalTint
    {
        get => _showGlobalTint;
        set
        {
            if (Set(ref _showGlobalTint, value)) Raise(nameof(EffectiveGlobalTint));
        }
    }

    public System.Windows.Media.Brush? EffectiveGlobalTint => ShowGlobalTint
        ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x3D, 0x8B, 0xFD))
        : null;

    public bool IsImportingCode
    {
        get => _isImportingCode;
        set
        {
            if (Set(ref _isImportingCode, value)) RelayCommand.Refresh();
        }
    }

    public string ShareCodeInput
    {
        get => _shareCodeInput;
        set
        {
            if (Set(ref _shareCodeInput, value)) RelayCommand.Refresh();
        }
    }

    public string HoverText
    {
        get => _hoverText;
        private set => Set(ref _hoverText, value);
    }

    public string GlobalFallbackText
    {
        get => _globalFallbackText;
        private set => Set(ref _globalFallbackText, value);
    }

    public bool CanEdit => _main.Mount.State == MountState.Stopped;
    public bool IsLocked => !CanEdit;
    public bool CanUndo => CanEdit && _undoStack.Count > 0;
    public bool CanRedo => CanEdit && _redoStack.Count > 0;

    public string LockedText => _main.Mount.State == MountState.Running
        ? "Streaming is running. Stop it to edit hybrid map layers."
        : "Streaming is starting or stopping. Layers can be edited once it has stopped.";

    public string? SaveError
    {
        get => _saveError;
        private set => Set(ref _saveError, value);
    }

    public string ToastText
    {
        get => _toastText;
        private set => Set(ref _toastText, value);
    }

    public bool ShowToast
    {
        get => _showToast;
        private set => Set(ref _showToast, value);
    }

    public void OnShown()
    {
        ReloadFromDisk();
        string? xplane = _document.Get("xplane");
        if (!_loadingScenery && xplane != _loadedXPlane)
            _ = LoadGlobalSceneryAsync(xplane);
    }

    public void SetHover(TileCoordinate? tile)
    {
        if (tile is not { } t)
        {
            HoverText = "";
            return;
        }
        HybridLayerRow? owner = null;
        foreach (HybridLayerRow layer in Layers)
        {
            if (layer.IsVisible && layer.Tiles.Contains(t))
            {
                owner = layer;
                break;
            }
        }
        string source = owner is not null
            ? $"{owner.Name} ({owner.SelectedProvider?.Value ?? "custom"})"
            : $"Global fallback ({_document.Get("texture-provider") ?? "bing,esri"})";
        HoverText = $"{t.Name} · {source}";
    }

    public void HandleMapEdit(TileEditEventArgs e)
    {
        if (!CanEdit) return;
        if (ActiveLayer is null)
        {
            if (!e.IsAdd && !e.IsToggleSingle) return;
            HybridLayerRow created = CreateDefaultLayerRow();
            Layers.Insert(0, created);
            ActiveLayer = created;
            created.EditTiles(e.Tiles, e.IsAdd, e.IsToggleSingle);
            CommitLayerChange();
            return;
        }
        if (ActiveLayer.EditTiles(e.Tiles, e.IsAdd, e.IsToggleSingle))
            CommitLayerChange();
    }

    private void Undo()
    {
        if (!CanUndo) return;
        HistorySnapshot previous = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        if (_committedSnapshot is not null)
        {
            _redoStack.Add(_committedSnapshot);
            if (_redoStack.Count > MaxHistory) _redoStack.RemoveAt(0);
        }
        RestoreSnapshot(previous, "Undone");
    }

    private void Redo()
    {
        if (!CanRedo) return;
        HistorySnapshot next = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);
        if (_committedSnapshot is not null)
        {
            _undoStack.Add(_committedSnapshot);
            if (_undoStack.Count > MaxHistory) _undoStack.RemoveAt(0);
        }
        RestoreSnapshot(next, "Redone");
    }

    private void RestoreSnapshot(HistorySnapshot snapshot, string toast)
    {
        _restoringHistory = true;
        try
        {
            Layers.Clear();
            foreach (HybridLayer layer in snapshot.Layers)
                Layers.Add(BuildLayerRow(layer));

            _activeLayer = snapshot.ActiveLayerName is not null
                ? Layers.FirstOrDefault(l => string.Equals(l.Name, snapshot.ActiveLayerName, StringComparison.OrdinalIgnoreCase)) ?? (Layers.Count > 0 ? Layers[0] : null)
                : (Layers.Count > 0 ? Layers[0] : null);
            if (_activeLayer is not null) _activeLayer.IsActive = true;

            Raise(nameof(ActiveLayer));
            Raise(nameof(HasActiveLayer));
            Raise(nameof(ActiveLayerStatus));
            _committedSnapshot = CaptureSnapshot();
            SaveLayers(toast);
        }
        finally
        {
            _restoringHistory = false;
            Raise(nameof(CanUndo));
            Raise(nameof(CanRedo));
            RelayCommand.Refresh();
        }
    }

    private HistorySnapshot CaptureSnapshot() =>
        new([.. Layers.Select(l => l.ToModel())], ActiveLayer?.Name);

    private void CommitLayerChange(string toast = "Saved")
    {
        if (!_restoringHistory && _committedSnapshot is not null)
        {
            _undoStack.Add(_committedSnapshot);
            if (_undoStack.Count > MaxHistory) _undoStack.RemoveAt(0);
            _redoStack.Clear();
        }
        _committedSnapshot = CaptureSnapshot();
        SaveLayers(toast);
        Raise(nameof(CanUndo));
        Raise(nameof(CanRedo));
        RelayCommand.Refresh();
    }

    private void ExportJson()
    {
        try
        {
            var dialog = new SaveFileDialog
            {
                Title = "Export Hybrid Map preset",
                Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*",
                DefaultExt = ".json",
                FileName = $"orthostreamxp-hybrid-{DateTime.Now:yyyyMMdd}.json",
            };
            if (dialog.ShowDialog() != true) return;

            string json = BuildPresetJson();
            File.WriteAllText(dialog.FileName, json, new UTF8Encoding(false));
            SaveError = null;
            NotifyToast("Exported JSON");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveError = $"Could not export JSON: {ex.Message}";
        }
    }

    private void ImportJson()
    {
        if (!CanEdit) return;
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = "Import Hybrid Map preset",
                Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*",
                DefaultExt = ".json",
            };
            if (dialog.ShowDialog() != true) return;

            string raw = File.ReadAllText(dialog.FileName, Encoding.UTF8);
            ApplyPresetPayload(raw, "Imported JSON");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or SettingsException or FormatException)
        {
            SaveError = $"Could not import JSON: {ex.Message}";
        }
    }

    private void CopyShareCode()
    {
        try
        {
            string json = BuildPresetJson();
            byte[] utf8 = Encoding.UTF8.GetBytes(json);
            using var ms = new MemoryStream();
            using (var gzip = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                gzip.Write(utf8, 0, utf8.Length);
            string code = ShareCodePrefix + Convert.ToBase64String(ms.ToArray());
            Clipboard.SetText(code);
            SaveError = null;
            NotifyToast("Share code copied");
        }
        catch (Exception ex)
        {
            SaveError = $"Could not copy share code: {ex.Message}";
        }
    }

    private void ConfirmImportCode()
    {
        if (!CanEdit) return;
        try
        {
            ApplyPresetPayload(ShareCodeInput.Trim(), "Imported from share code");
            IsImportingCode = false;
            ShareCodeInput = "";
        }
        catch (Exception ex) when (ex is JsonException or SettingsException or FormatException or InvalidDataException)
        {
            SaveError = $"Invalid share code: {ex.Message}";
        }
    }

    private string BuildPresetJson()
    {
        IReadOnlyList<CustomMapSource> sources = [];
        try
        {
            sources = CustomMapSources.ParseSources(_document.Get(CustomMapSources.SourcesKey));
        }
        catch (SettingsException)
        {
        }

        var dto = new HybridPresetDto(
            Version: 1,
            GlobalProvider: _document.Get("texture-provider") ?? "bing,esri",
            Sources: [.. sources.Select(s => new CustomSourceDto(s.Name, s.UrlTemplate))],
            Layers: [.. Layers.Select(l => new HybridLayerDto(
                l.Name,
                l.ColorHex,
                l.IsVisible,
                l.SelectedProvider?.Value ?? "bing,esri",
                CustomMapSources.FormatCompactTiles(l.Tiles)))]);

        return JsonSerializer.Serialize(dto, JsonOptions);
    }

    private void ApplyPresetPayload(string payload, string toast)
    {
        string json;
        if (payload.StartsWith(ShareCodePrefix, StringComparison.OrdinalIgnoreCase))
        {
            string base64 = payload[ShareCodePrefix.Length..].Trim();
            byte[] compressed = Convert.FromBase64String(base64);
            using var input = new MemoryStream(compressed);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var reader = new StreamReader(gzip, Encoding.UTF8);
            json = reader.ReadToEnd();
        }
        else
        {
            json = payload;
        }

        HybridPresetDto preset = JsonSerializer.Deserialize<HybridPresetDto>(json, JsonOptions)
            ?? throw new SettingsException("Empty preset data.");
        if (preset.Layers is null)
            throw new SettingsException("The preset does not contain any layers.");

        var existingSources = new List<CustomMapSource>();
        try
        {
            existingSources.AddRange(CustomMapSources.ParseSources(_document.Get(CustomMapSources.SourcesKey)));
        }
        catch (SettingsException)
        {
        }

        if (preset.Sources is { Count: > 0 })
        {
            foreach (CustomSourceDto src in preset.Sources)
            {
                if (string.IsNullOrWhiteSpace(src.Name) || string.IsNullOrWhiteSpace(src.UrlTemplate)) continue;
                if (CustomMapSources.ValidateSource(src.Name, src.UrlTemplate) is not null) continue;
                if (existingSources.Any(s => string.Equals(s.Name, src.Name.Trim(), StringComparison.OrdinalIgnoreCase))) continue;
                existingSources.Add(new CustomMapSource(src.Name.Trim(), src.UrlTemplate.Trim()));
            }
            string formattedSources = CustomMapSources.FormatSources(existingSources);
            _document.Set(CustomMapSources.SourcesKey, formattedSources.Length == 0 ? null : formattedSources);
        }

        RefreshProviderChoices();

        var importedLayers = new List<HybridLayer>();
        int idx = 0;
        foreach (HybridLayerDto item in preset.Layers)
        {
            string name = CustomMapSources.SanitizeLayerName(item.Name ?? $"Layer {idx + 1}");
            string color = string.IsNullOrWhiteSpace(item.ColorHex)
                ? CustomMapSources.DefaultPalette[idx % CustomMapSources.DefaultPalette.Length]
                : item.ColorHex.Trim();
            string providers = string.IsNullOrWhiteSpace(item.Providers) ? "bing,esri" : item.Providers.Trim();
            HashSet<TileCoordinate> tiles = CustomMapSources.ParseCompactTiles(item.Tiles ?? "");
            importedLayers.Add(new HybridLayer(name, color, item.IsVisible, providers, tiles));
            idx++;
        }

        _restoringHistory = true;
        try
        {
            Layers.Clear();
            foreach (HybridLayer layer in importedLayers)
                Layers.Add(BuildLayerRow(layer));
            _activeLayer = Layers.Count > 0 ? Layers[0] : null;
            if (_activeLayer is not null) _activeLayer.IsActive = true;
            Raise(nameof(ActiveLayer));
            Raise(nameof(HasActiveLayer));
            Raise(nameof(ActiveLayerStatus));
        }
        finally
        {
            _restoringHistory = false;
        }

        CommitLayerChange(toast);

        if (Layers.FirstOrDefault(l => l.TileCount > 0) is { } firstWithTiles)
            FrameTiles(firstWithTiles.Tiles);
    }

    private void RefreshProviderChoices()
    {
        var customChoices = new List<Choice>();
        try
        {
            foreach (CustomMapSource src in CustomMapSources.ParseSources(_document.Get(CustomMapSources.SourcesKey)))
                customChoices.Add(new Choice(src.Name, src.Name));
        }
        catch (SettingsException ex)
        {
            SaveError = ex.Message;
        }
        _layerProviders = [.. customChoices, .. BuiltInLayerProviders];
        GlobalFallbackText = _document.Get("texture-provider") ?? "bing,esri";
    }

    private void ReloadFromDisk()
    {
        _document = SettingsDocument.Load(SettingsDocument.DefaultPath);
        RefreshProviderChoices();

        string? diskOverrides = _document.Get(CustomMapSources.OverridesKey);
        if (_initialized && string.Equals(diskOverrides, _lastSavedOverrides, StringComparison.Ordinal))
        {
            foreach (HybridLayerRow row in Layers)
                row.UpdateChoices(_layerProviders);
            RelayCommand.Refresh();
            return;
        }

        _initialized = true;
        _undoStack.Clear();
        _redoStack.Clear();
        string? prevActiveName = ActiveLayer?.Name;
        Layers.Clear();
        try
        {
            foreach (HybridLayer layer in CustomMapSources.ParseLayers(diskOverrides))
                Layers.Add(BuildLayerRow(layer));
        }
        catch (SettingsException ex)
        {
            SaveError = ex.Message;
        }

        ActiveLayer = prevActiveName is not null
            ? Layers.FirstOrDefault(l => string.Equals(l.Name, prevActiveName, StringComparison.OrdinalIgnoreCase)) ?? (Layers.Count > 0 ? Layers[0] : null)
            : (Layers.Count > 0 ? Layers[0] : null);

        _lastSavedOverrides = diskOverrides;
        _committedSnapshot = CaptureSnapshot();
        RebuildColorLayers();
        Raise(nameof(CanUndo));
        Raise(nameof(CanRedo));
        RelayCommand.Refresh();
    }

    private HybridLayerRow BuildLayerRow(HybridLayer layer) => new(
        layer,
        _layerProviders,
        OnLayerPropertyChanged,
        row => ActiveLayer = row,
        MoveLayer,
        FrameLayer,
        ClearLayer,
        RemoveLayer);

    private HybridLayerRow CreateDefaultLayerRow()
    {
        int index = Layers.Count;
        string color = CustomMapSources.DefaultPalette[index % CustomMapSources.DefaultPalette.Length];
        string defaultProvider = _layerProviders.Count > 0 ? _layerProviders[0].Value : "bing,esri";
        return BuildLayerRow(new HybridLayer($"Layer {index + 1}", color, true, defaultProvider, new HashSet<TileCoordinate>()));
    }

    private void AddNewLayer()
    {
        if (!CanEdit) return;
        HybridLayerRow row = CreateDefaultLayerRow();
        Layers.Insert(0, row);
        ActiveLayer = row;
        CommitLayerChange();
    }

    private void ApplyRegionToActiveLayer(bool add)
    {
        if (!CanEdit || Regions.Selected?.Region is not { } region) return;
        if (ActiveLayer is null)
        {
            if (!add) return;
            string color = CustomMapSources.DefaultPalette[Layers.Count % CustomMapSources.DefaultPalette.Length];
            string defaultProvider = _layerProviders.Count > 0 ? _layerProviders[0].Value : "bing,esri";
            HybridLayerRow newRow = BuildLayerRow(new HybridLayer(region.Name, color, true, defaultProvider, new HashSet<TileCoordinate>(region.Tiles), region));
            Layers.Insert(0, newRow);
            ActiveLayer = newRow;
            CommitLayerChange();
            FrameTiles(region.Tiles);
            return;
        }

        if (ActiveLayer.EditTiles(region.Tiles, add, false))
            CommitLayerChange();
        if (add) FrameTiles(region.Tiles);
    }

    private void MoveLayer(HybridLayerRow row, int delta)
    {
        if (!CanEdit) return;
        int idx = Layers.IndexOf(row);
        int target = idx + delta;
        if (idx < 0 || target < 0 || target >= Layers.Count) return;
        Layers.Move(idx, target);
        CommitLayerChange();
    }

    private void FrameLayer(HybridLayerRow row) => FrameTiles(row.Tiles);

    private void ClearLayer(HybridLayerRow row)
    {
        if (!CanEdit || row.TileCount == 0) return;
        row.ClearTiles();
        CommitLayerChange();
    }

    private void RemoveLayer(HybridLayerRow row)
    {
        if (!CanEdit) return;
        int idx = Layers.IndexOf(row);
        if (idx < 0) return;
        Layers.RemoveAt(idx);
        if (ActiveLayer == row)
            ActiveLayer = Layers.Count > 0 ? Layers[Math.Min(idx, Layers.Count - 1)] : null;
        CommitLayerChange();
    }

    private void OnLayerPropertyChanged()
    {
        if (_restoringHistory) return;
        CommitLayerChange();
    }

    private void SaveLayers(string toast = "Saved")
    {
        RebuildColorLayers();
        Raise(nameof(ActiveLayerStatus));
        string formatted = CustomMapSources.FormatLayers(Layers.Select(l => l.ToModel()));
        string? stored = formatted.Length == 0 ? null : formatted;
        _document.Set(CustomMapSources.OverridesKey, stored);
        try
        {
            _document.Save();
            _lastSavedOverrides = stored;
            SaveError = null;
            NotifyToast(toast);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveError = $"The hybrid map settings could not be saved: {ex.Message}";
        }
    }

    private void NotifyToast(string text)
    {
        ToastText = text;
        ShowToast = true;
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(2);
        _toastTimer.Start();
    }

    private void RebuildColorLayers()
    {
        var list = new List<MapColorLayer>();
        foreach (HybridLayerRow row in Layers)
        {
            if (!row.IsVisible || row.Tiles.Count == 0) continue;
            list.Add(new MapColorLayer(row.Tiles, row.SwatchColor, row == _activeLayer));
        }
        ColorLayers = list;
    }

    private void FrameTiles(IReadOnlyCollection<TileCoordinate> tiles)
    {
        if (tiles.Count == 0) return;
        int[] lats = [.. tiles.Select(t => t.Lat).Order()], lons = [.. tiles.Select(t => t.Lon).Order()];
        int low = tiles.Count >= 50 ? tiles.Count / 50 : 0, high = tiles.Count - 1 - low;
        FrameRequested?.Invoke(this, new MapFrame(lons[low], lats[low], lons[high] + 1, lats[high] + 1));
    }

    private async Task LoadGlobalSceneryAsync(string? folder)
    {
        _loadedXPlane = folder;
        if (string.IsNullOrWhiteSpace(folder))
        {
            Map.SetAvailable([]);
            return;
        }
        _loadingScenery = true;
        try
        {
            IReadOnlyList<TileCoordinate> tiles = await Task.Run(() => new GlobalScenery(folder).Tiles()).ConfigureAwait(true);
            Map.SetAvailable(tiles);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Hybrid Map: Global Scenery could not be read: {ex.Message}");
        }
        finally
        {
            _loadingScenery = false;
        }
    }

    private sealed record HistorySnapshot(IReadOnlyList<HybridLayer> Layers, string? ActiveLayerName);
    private sealed record HybridPresetDto(int Version, string? GlobalProvider, List<CustomSourceDto>? Sources, List<HybridLayerDto> Layers);
    private sealed record CustomSourceDto(string Name, string UrlTemplate);
    private sealed record HybridLayerDto(string Name, string ColorHex, bool IsVisible, string Providers, string Tiles);
}