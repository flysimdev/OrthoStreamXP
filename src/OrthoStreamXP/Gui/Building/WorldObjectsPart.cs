using OrthoGlobalXP.Geo;
using OrthoLifeXP.Osm;
using OrthoLifeXP.Overture;
using OrthoLifeXP.Packages;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Gui;

/// <summary>A level of tree heights the world objects offer.</summary>
internal sealed record TreeLevelChoice(int Level, string Title, string Detail);

/// <summary>How many of the buildings OpenStreetMap lacks are added.</summary>
internal sealed record MoreBuildingsChoice(MoreBuildings Level, string Title, string Detail);

/// <summary>How much newer than a tile's map Geofabrik's has to be for the tile to be picked.</summary>
internal sealed record MapAgeChoice(int Days, string Title);

/// <summary>What the world objects are made with.</summary>
/// <param name="Store">Where their choices are kept.</param>
/// <param name="Downloads">The folder the maps, tree heights and added buildings are kept in.</param>
/// <param name="Worker">sceneryobjects-build.exe, which builds.</param>
internal sealed record WorldObjectsTools(SceneryObjectsPreferencesStore Store, string Downloads, SceneryObjectsWorker Worker)
{
    /// <summary>What Geofabrik is asked through; null for the network.</summary>
    public HttpMessageHandler? Http { get; init; }

    /// <summary>Those of the program: its folders and the worker beside it.</summary>
    public static WorldObjectsTools Default => new(new SceneryObjectsPreferencesStore(SceneryObjectsPreferencesStore.DefaultPath),
        Path.Join(AppPaths.Root, "scenery-objects"), new SceneryObjectsWorker(SceneryObjectsWorker.DefaultPath));
}

/// <summary>
/// The world objects: buildings, forests, roads, railways, power lines and the rest made from OpenStreetMap on this PC (the
/// SceneryObjects engine, OrthoLifeXP's, run in sceneryobjects-build.exe: <see cref="SceneryObjectsWorker"/>), one OrthoLife_*
/// package per layer, always in X-Plane's Custom Scenery and listed in scenery_packs.ini in the order they need
/// (<see cref="SceneryObjectsPacks"/>). The maps (Geofabrik), tree heights (Meta) and, if chosen, the buildings
/// OpenStreetMap lacks (Overture Maps) are downloaded once.
/// </summary>
internal sealed class WorldObjectsPart : SceneryPart
{
    private readonly IBuildReport _report;
    private readonly Func<string?> _xplane;
    private readonly WorldObjectsTools _tools;
    private readonly Func<IReadOnlyCollection<TileCoordinate>, CancellationToken, Task<IReadOnlyDictionary<TileCoordinate, string>>> _findGround;
    private readonly SavedChoices<SceneryObjectsPreferences> _choices;
    private bool _rebuild, _isCheckingMap, _isBuilding;
    private string _mapCheckProblem = "";
    private int _mapAge = 30;
    /// <summary>The tiles as last checked, and the folder they were in; null before.</summary>
    private Dictionary<TileCoordinate, TileMapAge>? _mapAges;
    private string? _checkedFolder;
    /// <summary>The tiles picked for their newer map and not built from it since.</summary>
    private readonly HashSet<TileCoordinate> _toUpdate = [];

    /// <param name="xplane">The X-Plane folder of the settings; null while there is none.</param>
    /// <param name="findGround">The packages that have another ground than X-Plane's own for some tiles: photo tiles with corrected water.</param>
    public WorldObjectsPart(IBuildReport report, Func<string?> xplane, WorldObjectsTools tools,
        Func<IReadOnlyCollection<TileCoordinate>, CancellationToken, Task<IReadOnlyDictionary<TileCoordinate, string>>> findGround)
    {
        _report = report;
        _xplane = xplane;
        _tools = tools;
        _findGround = findGround;
        _choices = new SavedChoices<SceneryObjectsPreferences>(tools.Store);
        var downloads = new SceneryObjectsDownloads(tools.Downloads);
        Downloaded = [.. Enum.GetValues<DownloadKind>().Select(kind => new DownloadedData(downloads, kind, () => !IsCheckingMap && !_isBuilding, OnDeleted))];
    }

    /// <summary>The levels of tree heights, finest first; the pixel sizes are the engine's, at the equator.</summary>
    public static IReadOnlyList<TreeLevelChoice> TreeLevels { get; } =
    [
        new(0, "0 · finest (1.2 m pixels)", "The most single trees. About 1.8 GB of tree heights to download for a tile, once."),
        new(1, "1 · fine (2.4 m pixels)", "Nearly all single trees. About 600 MB for a tile."),
        new(2, "2 · medium (4.8 m pixels)", "Woods as fine, fewer of the small single trees. About 200 MB for a tile."),
        new(3, "3 · coarse (9.6 m pixels)", "Woods, but few single trees. About 70 MB for a tile."),
    ];

    /// <summary>How many buildings may be added, fewest first; the sizes are the engine's.</summary>
    public static IReadOnlyList<MoreBuildingsChoice> MoreBuildingsLevels { get; } =
    [
        new(MoreBuildings.Off, "Off", "Only the buildings OpenStreetMap has."),
        new(MoreBuildings.Low, "Low · from 100 m²", "Adds the larger ones seen on satellite pictures. Up to several hundred MB more to download for a tile, once."),
        new(MoreBuildings.Medium, "Medium · from 75 m²", "Adds medium-sized houses too. The same download as Low, but X-Plane may run slower in large cities."),
        new(MoreBuildings.High, "High · from 50 m²", "Adds small houses too. The same download as Low, but the most for X-Plane to load and draw."),
    ];

    public override string Name => "World objects";

    /// <summary>X-Plane's Custom Scenery, where the packages go; null while there is no X-Plane folder.</summary>
    public string? CustomScenery => _xplane() is { } xplane ? Path.Join(xplane, "Custom Scenery") : null;

    /// <summary>The level of tree heights, 0 to 3; <see cref="SceneryObjectsPreferences.DefaultTreeLevel"/> unless chosen.</summary>
    public int TreeLevel
    {
        get => TreeLevels.Any(l => l.Level == _choices.Current.TreeLevel) ? _choices.Current.TreeLevel : SceneryObjectsPreferences.DefaultTreeLevel;
        set
        {
            if (!_choices.Change(c => c with { TreeLevel = value })) return;
            Raise();
            Raise(nameof(TreeLevelDetail));
        }
    }

    public string TreeLevelDetail => TreeLevels.First(l => l.Level == TreeLevel).Detail;

    /// <summary>Lamps along every road and railway; off unless chosen.</summary>
    public bool LampsEverywhere
    {
        get => _choices.Current.LampsEverywhere;
        set
        {
            if (_choices.Change(c => c with { LampsEverywhere = value })) Raise();
        }
    }

    /// <summary>How many of the buildings OpenStreetMap lacks are added; none unless chosen.</summary>
    public MoreBuildings MoreBuildings
    {
        get => MoreBuildingsLevels.Any(l => l.Level == _choices.Current.MoreBuildings) ? _choices.Current.MoreBuildings : MoreBuildings.Off;
        set
        {
            if (!_choices.Change(c => c with { MoreBuildings = value })) return;
            Raise();
            Raise(nameof(MoreBuildingsDetail));
        }
    }

    public string MoreBuildingsDetail => MoreBuildingsLevels.First(l => l.Level == MoreBuildings).Detail;

    /// <summary>
    /// Whether a build of these tiles gets the newest maps: when any was picked to be updated (<see cref="PickToUpdate"/>) and is not
    /// yet. All others are built from the maps kept, if there are any.
    /// </summary>
    public bool GetsNewerMap(IEnumerable<TileCoordinate> tiles) => tiles.Any(_toUpdate.Contains);

    /// <summary>Has the next build of the outdated tiles get their newer maps; returns those tiles.</summary>
    public IReadOnlyList<TileCoordinate> PickToUpdate()
    {
        IReadOnlyList<TileCoordinate> tiles = OutdatedTiles;
        _toUpdate.Clear();
        _toUpdate.UnionWith(tiles);
        return tiles;
    }

    /// <summary>Makes every layer of the tiles anew, even where nothing changed; for this window only, not remembered.</summary>
    public bool Rebuild { get => _rebuild; set => Set(ref _rebuild, value); }

    /// <summary>The maps, tree heights and added buildings kept for the next build, which can be deleted.</summary>
    public IReadOnlyList<DownloadedData> Downloaded { get; }

    /// <summary>Downloads are being deleted: nothing may be built from them meanwhile.</summary>
    public bool IsDeletingDownloads => Downloaded.Any(d => d.Deleting);

    private void OnDeleted(DownloadedData data, string result, bool failed)
    {
        _report.AddLog(result, failed);
        if (data.Kind != DownloadKind.Maps) return;
        // What an update would download is not what the check said any more.
        _mapAges = null;
        RaiseMapCheck();
    }

    private void MeasureDownloads()
    {
        foreach (DownloadedData data in Downloaded) _ = data.MeasureAsync();
    }

    /// <summary>How much newer a map may be asked for: Geofabrik has a new one every day.</summary>
    public static IReadOnlyList<MapAgeChoice> MapAges { get; } =
        [new(0, "by any time"), new(7, "by a week or more"), new(30, "by a month or more"), new(90, "by 3 months or more")];

    public int MapAge
    {
        get => _mapAge;
        set
        {
            if (Set(ref _mapAge, value)) RaiseMapCheck();
        }
    }

    public bool IsCheckingMap
    {
        get => _isCheckingMap;
        private set
        {
            if (!Set(ref _isCheckingMap, value)) return;
            RaiseMapCheck();
        }
    }

    /// <summary>Some built tile has a newer map, by however little: there is something to pick from.</summary>
    public bool HasNewerMaps => !IsCheckingMap && _mapAges is { } ages && ages.Values.Any(t => t.IsOutdated);

    /// <summary>The built tiles whose map is older than Geofabrik's by <see cref="MapAge"/> or more, as last checked; also those of which it is not known.</summary>
    public IReadOnlyList<TileCoordinate> OutdatedTiles => [.. Outdated.Select(t => t.Key)];

    /// <summary>What the check of the maps found; empty before.</summary>
    public string MapCheckText
    {
        get
        {
            if (IsCheckingMap) return "Asking Geofabrik for the dates of its maps…";
            if (_mapCheckProblem.Length > 0) return _mapCheckProblem;
            if (_mapAges is not { } ages) return "";
            if (ages.Count == 0) return "No world objects are built yet.";
            int newer = ages.Values.Count(t => t.IsOutdated);
            if (newer == 0) return FormattableString.Invariant($"All {ages.Count:N0} built tiles have the newest map.");
            string text = FormattableString.Invariant($"{newer:N0} of {ages.Count:N0} built tiles have a newer map");
            if (ages.Values.Where(t => t.IsOutdated).Min(t => t.Used) is { } oldest) text += FormattableString.Invariant($", the oldest is of {oldest:d MMM yyyy}");
            long bytes = Outdated.SelectMany(t => t.Value.Downloads).Distinct().Sum(d => d.Bytes);
            return text + FormattableString.Invariant($". To pick: {Outdated.Count():N0}") + (bytes > 0 ? FormattableString.Invariant($", {bytes / 1e6:N0} MB of maps to download.") : ".");
        }
    }

    private IEnumerable<KeyValuePair<TileCoordinate, TileMapAge>> Outdated =>
        IsCheckingMap || _mapAges is null ? [] : _mapAges.Where(t => t.Value.IsOutdated && (t.Value.Used is not { } used || t.Value.Newest - used >= TimeSpan.FromDays(MapAge)));

    /// <summary>Asks Geofabrik for the dates of its maps of the built tiles; nothing is downloaded but its list of regions, once.</summary>
    public async Task CheckMapAsync()
    {
        if (IsCheckingMap || IsDeletingDownloads || CustomScenery is not { } folder) return;
        _mapAges = null;
        _mapCheckProblem = "";
        IsCheckingMap = true;
        try
        {
            IReadOnlyList<TileMapAge> found = await Task.Run(async () =>
            {
                using var client = new HttpClient(_tools.Http ?? new SocketsHttpHandler(), disposeHandler: _tools.Http is null) { Timeout = Timeout.InfiniteTimeSpan };
                client.DefaultRequestHeaders.UserAgent.ParseAdd("OrthoStreamXP");
                using var extracts = new OsmExtracts(client, _tools.Downloads);
                return await MapCheck.RunAsync(folder, [], extracts, new Progress<string>(), CancellationToken.None).ConfigureAwait(false);
            }).ConfigureAwait(true);
            _mapAges = found.ToDictionary(t => new TileCoordinate(t.Tile.Lat, t.Tile.Lon));
            _checkedFolder = folder;
        }
        catch (Exception ex)
        {
            // Runs unawaited from a button: nothing that goes wrong may vanish.
            _mapCheckProblem = $"The maps could not be checked: {ex.Message}";
            Log.Warning($"{Name}: {_mapCheckProblem}");
        }
        finally
        {
            IsCheckingMap = false;
        }
        if (_mapCheckProblem.Length == 0) _report.AddLog(MapCheckText);
    }

    /// <summary>Of which day the tile's map is, for the tile under the mouse; empty if not checked.</summary>
    public string MapDetail(TileCoordinate tile) =>
        _mapAges is null || !_mapAges.TryGetValue(tile, out TileMapAge? age) ? ""
        : (age.Used is { } used ? FormattableString.Invariant($" · map of {used:d MMM yyyy}") : " · map of unknown date") + (age.IsOutdated ? FormattableString.Invariant($", newer one of {age.Newest:d MMM yyyy}") : "");

    public override void OnShown()
    {
        MeasureDownloads();
        if (_mapAges is null || _checkedFolder == CustomScenery) return;
        _mapAges = null;
        _toUpdate.Clear();
        RaiseMapCheck();
    }

    private void RaiseMapCheck()
    {
        Raise(nameof(MapCheckText));
        Raise(nameof(HasNewerMaps));
        Raise(nameof(OutdatedTiles));
        RelayCommand.Refresh();
    }

    /// <summary>The tile was brought up to date with the newest map: it is not to be picked again.</summary>
    private void MapUpdated(string name)
    {
        if (!TileCoordinate.TryParse(name, out TileCoordinate tile)) return;
        _toUpdate.Remove(tile);
        if (_mapAges is null || !_mapAges.TryGetValue(tile, out TileMapAge? age)) return;
        _mapAges[tile] = age with { Used = age.Newest, IsOutdated = false, Downloads = [] };
        RaiseMapCheck();
    }

    public override bool CanBuild => CustomScenery is not null;

    public override IEnumerable<TileCoordinate> FindBuiltTiles() =>
        CustomScenery is { } folder ? Layers.In(folder).Keys.Select(t => new TileCoordinate(t.Lat, t.Lon)) : [];

    public override string? CheckBeforeBuild() =>
        CustomScenery is null ? "Choose your X-Plane folder in Settings first."
        : SystemCheck.IsXPlaneRunning() ? "X-Plane is running and reads Custom Scenery: close it before building world objects."
        : null;

    public override async Task<string> BuildAsync(IReadOnlyList<TileCoordinate> tiles, CancellationToken cancellationToken)
    {
        string xplane = _xplane() ?? throw new DirectoryNotFoundException("Choose your X-Plane folder in Settings first.");
        string output = Path.Join(xplane, "Custom Scenery");
        var request = new SceneryObjectsRequest(xplane, output, _tools.Downloads, TreeLevel, GetsNewerMap(tiles), [.. tiles.Select(t => t.Name)], Rebuild)
        {
            LampsEverywhere = LampsEverywhere,
            MoreBuildings = MoreBuildings,
            Meshes = [.. (await _findGround(tiles, cancellationToken).ConfigureAwait(true)).GroupBy(g => g.Value, g => g.Key.Name).Select(g => (g.Key, (IReadOnlyList<string>)[.. g]))],
        };
        _report.AddLog(FormattableString.Invariant($"Building the world objects of {tiles.Count:N0} tiles into {output} (OrthoLife_* packages), tree heights of level {TreeLevel}")
               + (request.LampsEverywhere ? ", lamps on every road and railway" : "")
               + (request.MoreBuildings != MoreBuildings.Off ? $", buildings missing in OpenStreetMap: {request.MoreBuildings}" : "") + (request.NewerMap ? ", with the newest map" : "") + (request.Rebuild ? ", every layer anew" : ""));
        int built = 0, failed = 0;
        var downloads = new DownloadLine();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var progress = new Progress<WorkerMessage>(message =>
        {
            if (message.Kind == WorkerMessageKind.Built)
            {
                built++;
                if (request.NewerMap) MapUpdated(message.Tile);
            }
            else if (message.Kind == WorkerMessageKind.Failed) failed++;
            if (message.DownloadState is { } state) _report.ShowDownloads(downloads.Add(state, clock.Elapsed));
            else OnMessage(message);
        });
        _isBuilding = true;
        try
        {
            await _tools.Worker.RunAsync(request, progress, cancellationToken).ConfigureAwait(true);
        }
        finally
        {
            _isBuilding = false;
            MeasureDownloads();
            // Also after Stop: what was made by then is listed.
            var packs = new SceneryObjectsPacks(output);
            IReadOnlyList<string> listed = packs.AddMissing(), raised = packs.RaiseLandmarks();
            if (listed.Count > 0) _report.AddLog($"Listed in scenery_packs.ini: {string.Join(", ", listed)}.");
            if (raised.Count > 0) _report.AddLog($"Moved above the world objects in scenery_packs.ini, which would hide them: {string.Join(", ", raised)}.");
        }
        string result = FormattableString.Invariant($"{Name} done in {clock.Elapsed:hh\\:mm\\:ss}: {built:N0} built or up to date, {failed:N0} failed.");
        _report.AddLog(result, warning: failed > 0);
        return result;
    }

    /// <summary>A line of sceneryobjects-build.exe: the tile it names to the page, the rest to the log.</summary>
    private void OnMessage(WorkerMessage message)
    {
        if (message.Kind == WorkerMessageKind.Log || !TileCoordinate.TryParse(message.Tile, out TileCoordinate tile))
        {
            if (message.Text.Length > 0) _report.AddLog(message.Text);
            return;
        }
        switch (message.Kind)
        {
            case WorkerMessageKind.Waiting:
                _report.TileStarted(tile, "Waiting for the map of", building: false);
                return;
            case WorkerMessageKind.Building:
                _report.TileStarted(tile, "Building the world objects of");
                return;
            case WorkerMessageKind.Built:
                _report.AddLog($"{tile.Name} world objects {message.Text}");
                _report.TileDone(tile, MapTileState.Built);
                return;
            default:
                _report.AddLog($"{tile.Name} world objects failed: {message.Text}", warning: true);
                _report.TileDone(tile, MapTileState.Failed);
                return;
        }
    }
}
