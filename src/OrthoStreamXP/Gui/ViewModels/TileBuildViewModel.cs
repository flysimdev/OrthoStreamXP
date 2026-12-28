using System.Collections.ObjectModel;
using System.Windows.Input;
using OrthoGlobalXP.Airports;
using OrthoGlobalXP.Geo;
using OrthoGlobalXP.Imagery;
using OrthoGlobalXP.Regions;
using OrthoGlobalXP.Scenery;
using GlobalCity = OrthoGlobalXP.Regions.City;

namespace OrthoStreamXP.Gui;

/// <summary>A box of the map to show, in degrees.</summary>
internal sealed record MapFrame(double West, double South, double East, double North);

/// <summary>
/// The part of the Build tab (<see cref="BuildSceneryView"/>) that does not depend on what is built: the tiles X-Plane has scenery for on
/// the map, picked there or by region, X-Plane's runways on it, the build of the picked tiles with its progress, Stop and log.
/// What is built, where, and the tab's choices are the subclass's (<see cref="BuildSceneryViewModel"/>).
/// </summary>
internal abstract class TileBuildViewModel : ObservableObject, IPage
{
    private const int MaxLogLines = 2000;

    private readonly Func<string?> _xplane;
    private readonly string _logName;
    private string? _loadedXPlane;
    private bool _loading, _isBuilding;
    private string _hoverText = "", _status = "", _sceneryText = "", _downloadText = "";
    private int _progressValue, _progressMaximum = 1;
    private IReadOnlyList<Runway>? _runways;
    private AirportZoomPreview? _airportPreview;
    private Action? _stop;

    /// <param name="xplane">The X-Plane folder of the settings; null while there is none.</param>
    /// <param name="logName">What OrthoStreamXP's log calls the tab, such as "Build Scenery".</param>
    protected TileBuildViewModel(MountController mount, Func<string?> xplane, string logName)
    {
        Mount = mount;
        _xplane = xplane;
        _logName = logName;
        Regions = new RegionSearch(RegionCatalog.All);
        Map.Changed += (_, _) =>
        {
            Raise(nameof(SelectionText));
            RelayCommand.Refresh();
        };
        PickRegion = new RelayCommand(() => SelectRegion(true), () => IsIdle && Regions.Selected is not null && Map.AvailableCount > 0);
        DropRegion = new RelayCommand(() => SelectRegion(false), () => IsIdle && Regions.Selected is not null && Map.Selected.Count > 0);
        ClearPicks = new RelayCommand(Map.ClearSelection, () => IsIdle && Map.Selected.Count > 0);
        Build = new RelayCommand(() => _ = BuildAsync(), () => IsIdle && !_loading && Map.Selected.Count > 0 && CanBuild);
        Stop = new RelayCommand(() => _stop?.Invoke(), () => IsBuilding && _stop is not null);
        Mount.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(MountController.State)) return;
            Raise(nameof(RunningNote));
            OnMountStateChanged();
            RelayCommand.Refresh();
        };
    }

    /// <summary>Asks the view to show a part of the map.</summary>
    public event EventHandler<MapFrame>? FrameRequested;

    public TileMapModel Map { get; } = new();

    public RegionSearch Regions { get; }

    /// <summary>The cities the map names (Natural Earth's, in OrthoGlobalXP's engine).</summary>
    public IReadOnlyList<GlobalCity> Cities { get; } = CityCatalog.All;

    /// <summary>What the tab did, newest last; also written to OrthoStreamXP's log.</summary>
    public ObservableCollection<string> BuildLog { get; } = [];

    public ICommand PickRegion { get; }
    public ICommand DropRegion { get; }
    public ICommand ClearPicks { get; }
    public ICommand Build { get; }
    public ICommand Stop { get; }

    /// <summary>The line under the tab.</summary>
    public abstract string FootNote { get; }

    /// <summary>OpenStreetMap under the map's tiles.</summary>
    public abstract bool ShowStreetMap { get; set; }

    /// <summary>City names on the map.</summary>
    public abstract bool ShowCities { get; set; }

    /// <summary>That X-Plane's Global Scenery is being read, or why it cannot be; empty once it is.</summary>
    public string SceneryText { get => _sceneryText; private set => Set(ref _sceneryText, value); }

    /// <summary>X-Plane's runways, once read; the map draws them.</summary>
    public IReadOnlyList<Runway>? Runways { get => _runways; private set => Set(ref _runways, value); }

    /// <summary>The finer textures near airports, for the map; null when there are none.</summary>
    public AirportZoomPreview? AirportPreview { get => _airportPreview; protected set => Set(ref _airportPreview, value); }

    /// <summary>The tile under the mouse.</summary>
    public string HoverText { get => _hoverText; private set => Set(ref _hoverText, value); }

    public string Status { get => _status; protected set => Set(ref _status, value); }

    /// <summary>How far the build's downloads are, under the progress bar; empty for none.</summary>
    public string DownloadText { get => _downloadText; protected set => Set(ref _downloadText, value); }

    public int ProgressValue { get => _progressValue; protected set => Set(ref _progressValue, value); }

    public int ProgressMaximum { get => _progressMaximum; protected set => Set(ref _progressMaximum, value); }

    public bool IsBuilding
    {
        get => _isBuilding;
        private set
        {
            if (!Set(ref _isBuilding, value)) return;
            Raise(nameof(IsIdle));
            RelayCommand.Refresh();
        }
    }

    public bool IsIdle => !IsBuilding;

    public string SelectionText => Map.Selected.Count switch
    {
        0 => "No tiles picked",
        1 => "1 tile picked",
        int n => Invariant($"{n:N0} tiles picked"),
    };

    /// <summary>A note under the build button about what OrthoStreamXP running means for the build; empty for none.</summary>
    public virtual string RunningNote => "";

    protected MountController Mount { get; }

    /// <summary>The X-Plane folder of the settings; null while there is none.</summary>
    protected string? XPlaneFolder => _xplane();

    /// <summary>The picks of the last session have been put on the map: before that, the map's picks are not the person's.</summary>
    protected bool PicksRestored { get; private set; }

    /// <summary>The picked tiles by name (+50+014), for the choices to keep.</summary>
    protected string[] PickedTileNames => [.. Map.Selected.Select(t => t.Name).Order(StringComparer.Ordinal)];

    /// <summary>The tiles picked in the last session, by name.</summary>
    protected abstract IReadOnlyList<string> SavedPicks { get; }

    /// <summary>Whatever the tab needs before Build can be pressed, besides picked tiles.</summary>
    protected virtual bool CanBuild => true;

    /// <summary>Remembers the choices and the picked tiles, for the next start.</summary>
    public abstract void SaveChoices();

    /// <summary>Reads X-Plane's Global Scenery and runways the first time, and again when the X-Plane folder changed.</summary>
    public virtual void OnShown()
    {
        if (!IsBuilding && !_loading && _xplane() != _loadedXPlane) _ = LoadGlobalSceneryAsync();
        else RefreshBuiltTiles();
    }

    public void SetHover(TileCoordinate? tile)
    {
        if (tile is not { } t)
        {
            HoverText = "";
            return;
        }
        string what = Map.StateOf(t) == MapTileState.Built ? "built" : Map.IsAvailable(t) ? "X-Plane scenery" : "no X-Plane scenery (sea)";
        HoverText = $"{t.Name}: {what}{HoverDetail(t)}";
    }

    /// <summary>Added to the text of the tile under the mouse, such as the package it goes into.</summary>
    protected virtual string HoverDetail(TileCoordinate tile) => "";

    /// <summary>The tiles already built, for the map.</summary>
    protected abstract IEnumerable<TileCoordinate> FindBuiltTiles();

    /// <summary>What keeps a build from starting, such as a missing folder; null when it may start.</summary>
    protected virtual string? CheckBeforeBuild() => null;

    /// <summary>
    /// Builds <paramref name="tiles"/> (northernmost first), marking them on the map, stepping <see cref="ProgressValue"/> up to
    /// <see cref="ProgressMaximum"/> (one for each tile unless set otherwise), and setting <see cref="Status"/> at the end. Runs on the window's thread between its awaits.
    /// </summary>
    protected abstract Task RunBuildAsync(TileCoordinate[] tiles, CancellationToken cancellationToken);

    protected virtual void OnMountStateChanged()
    {
    }

    /// <summary>X-Plane's runways were read again (null while they are being read).</summary>
    protected virtual void OnRunwaysChanged()
    {
    }

    protected internal void RefreshBuiltTiles()
    {
        if (IsBuilding) return;
        try
        {
            Map.SetBuilt(FindBuiltTiles());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AddLog($"The packages' tiles could not be listed: {ex.Message}", warning: true);
        }
    }

    protected void AddLog(string line, bool warning = false)
    {
        if (warning) Log.Warning($"{_logName}: {line}");
        else Log.Info($"{_logName}: {line}");
        BuildLog.Add($"{DateTime.Now:HH:mm:ss}  {line}");
        while (BuildLog.Count > MaxLogLines) BuildLog.RemoveAt(0);
    }

    protected static string Invariant(FormattableString text) => FormattableString.Invariant(text);

    private void SelectRegion(bool pick)
    {
        if (Regions.Selected?.Region is not { } region) return;
        int before = Map.Selected.Count;
        Map.Select(region.Tiles, pick);
        int changed = Math.Abs(Map.Selected.Count - before), withScenery = region.Tiles.Count(Map.IsAvailable);
        AddLog(pick
            ? Invariant($"Picked {changed:N0} tiles of {region.Name}: it touches {region.Tiles.Count:N0}, {withScenery:N0} with X-Plane scenery")
            : Invariant($"Unpicked {changed:N0} tiles of {region.Name}"));
        if (pick) FrameTiles(region.Tiles);
    }

    /// <summary>Shows the tiles, leaving out the farthest few (Alaska's Aleutians, overseas islands) so the bulk fills the map.</summary>
    protected void FrameTiles(IReadOnlyCollection<TileCoordinate> tiles)
    {
        if (tiles.Count == 0) return;
        int[] lats = [.. tiles.Select(t => t.Lat).Order()], lons = [.. tiles.Select(t => t.Lon).Order()];
        int low = tiles.Count >= 50 ? tiles.Count / 50 : 0, high = tiles.Count - 1 - low;
        FrameRequested?.Invoke(this, new MapFrame(lons[low], lats[low], lons[high] + 1, lats[high] + 1));
    }

    private async Task LoadGlobalSceneryAsync()
    {
        string? folder = _xplane();
        _loadedXPlane = folder;
        if (folder is null)
        {
            Map.SetAvailable([]);
            SceneryText = "Choose your X-Plane folder in Settings first: the tiles are those of its Global Scenery.";
            return;
        }
        _loading = true;
        SceneryText = "Reading X-Plane's Global Scenery…";
        RelayCommand.Refresh();
        try
        {
            IReadOnlyList<TileCoordinate> tiles = await Task.Run(() => new GlobalScenery(folder).Tiles()).ConfigureAwait(true);
            Map.SetAvailable(tiles);
            SceneryText = "";
            RestorePicks();
            RefreshBuiltTiles();
            _ = LoadRunwaysAsync(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Map.SetAvailable([]);
            SceneryText = ex.Message;
            Log.Warning($"{_logName}: {ex.Message}");
        }
        catch (Exception ex)
        {
            // Runs unawaited from the page: nothing that goes wrong may vanish.
            Map.SetAvailable([]);
            SceneryText = $"X-Plane's Global Scenery could not be read: {ex.Message}";
            Log.Error($"{_logName}: X-Plane's Global Scenery could not be read", ex);
        }
        finally
        {
            _loading = false;
            RelayCommand.Refresh();
        }
    }

    /// <summary>The tiles picked in the last session, once X-Plane's are known (only those can be picked).</summary>
    private void RestorePicks()
    {
        if (PicksRestored) return;
        PicksRestored = true;
        TileCoordinate[] picked = [.. SavedPicks.Select(n => TileCoordinate.TryParse(n, out TileCoordinate t) ? t : (TileCoordinate?)null).OfType<TileCoordinate>()];
        if (picked.Length == 0) return;
        Map.Select(picked, true);
        FrameTiles(picked);
    }

    /// <summary>Reads X-Plane's runways in the background, for the map.</summary>
    private async Task LoadRunwaysAsync(string folder)
    {
        Runways = null;
        OnRunwaysChanged();
        try
        {
            IReadOnlyList<Runway> runways = await Task.Run(() => AirportData.LoadRunwaysAsync(folder)).ConfigureAwait(true);
            if (folder != _loadedXPlane) return;
            Runways = runways;
            OnRunwaysChanged();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AddLog($"X-Plane's apt.dat could not be read: {ex.Message}", warning: true);
        }
        catch (Exception ex)
        {
            // Runs unawaited: nothing that goes wrong may vanish.
            Log.Error($"{_logName}: X-Plane's runways could not be read", ex);
        }
    }

    private async Task BuildAsync()
    {
        if (CheckBeforeBuild() is { } problem)
        {
            Status = problem;
            AddLog(problem, warning: true);
            return;
        }
        SaveChoices();

        TileCoordinate[] tiles = [.. Map.Selected.OrderByDescending(t => t.Lat).ThenBy(t => t.Lon)];
        ProgressMaximum = tiles.Length;
        ProgressValue = 0;
        DownloadText = "";
        IsBuilding = true;
        using var cancel = new CancellationTokenSource();
        _stop = cancel.Cancel;
        RelayCommand.Refresh();
        Status = "Starting…";
        try
        {
            await RunBuildAsync(tiles, cancel.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Status = "Stopped.";
            AddLog(Status);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or HttpRequestException)
        {
            Status = $"The build stopped: {ex.Message}";
            AddLog(Status, warning: true);
        }
        catch (Exception ex)
        {
            // Runs unawaited from a button: nothing that goes wrong may vanish.
            Status = $"The build stopped: {ex.Message}";
            Log.Error($"{_logName}: the build stopped", ex);
            BuildLog.Add($"{DateTime.Now:HH:mm:ss}  {Status}");
        }
        finally
        {
            _stop = null;
            IsBuilding = false;
            RefreshBuiltTiles();
        }
    }
}
