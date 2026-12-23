using OrthoGlobalXP.Geo;
using OrthoLifeXP.Packages;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Gui;

/// <summary>A level of tree heights the world objects offer.</summary>
internal sealed record TreeLevelChoice(int Level, string Title, string Detail);

/// <summary>What the world objects are made with.</summary>
/// <param name="Store">Where their choices are kept.</param>
/// <param name="Downloads">The folder the maps and tree heights are kept in.</param>
/// <param name="Worker">sceneryobjects-build.exe, which builds.</param>
internal sealed record WorldObjectsTools(SceneryObjectsPreferencesStore Store, string Downloads, SceneryObjectsWorker Worker)
{
    /// <summary>Those of the program: its folders and the worker beside it.</summary>
    public static WorldObjectsTools Default => new(new SceneryObjectsPreferencesStore(SceneryObjectsPreferencesStore.DefaultPath),
        Path.Join(AppPaths.Root, "scenery-objects"), new SceneryObjectsWorker(SceneryObjectsWorker.DefaultPath));
}

/// <summary>
/// The world objects: buildings, forests, roads, railways, power lines and the rest made from OpenStreetMap on this PC (the
/// SceneryObjects engine, OrthoLifeXP's, run in sceneryobjects-build.exe: <see cref="SceneryObjectsWorker"/>), one OrthoLife_*
/// package per layer, always in X-Plane's Custom Scenery and listed in scenery_packs.ini in the order they need
/// (<see cref="SceneryObjectsPacks"/>). The maps (Geofabrik) and tree heights (Meta) are downloaded once.
/// </summary>
internal sealed class WorldObjectsPart : SceneryPart
{
    private readonly IBuildReport _report;
    private readonly Func<string?> _xplane;
    private readonly WorldObjectsTools _tools;
    private readonly Func<IReadOnlyCollection<TileCoordinate>, CancellationToken, Task<IReadOnlyDictionary<TileCoordinate, string>>> _findGround;
    private readonly SavedChoices<SceneryObjectsPreferences> _choices;
    private bool _rebuild;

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
    }

    /// <summary>The levels of tree heights, finest first; the pixel sizes are the engine's, at the equator.</summary>
    public static IReadOnlyList<TreeLevelChoice> TreeLevels { get; } =
    [
        new(0, "0 · finest (1.2 m pixels)", "The most single trees. About 1.8 GB of tree heights to download for a tile, once."),
        new(1, "1 · fine (2.4 m pixels)", "Nearly all single trees. About 600 MB for a tile."),
        new(2, "2 · medium (4.8 m pixels)", "Woods as fine, fewer of the small single trees. About 200 MB for a tile."),
        new(3, "3 · coarse (9.6 m pixels)", "Woods, but few single trees. About 70 MB for a tile."),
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

    public bool NewerMap
    {
        get => _choices.Current.NewerMap;
        set
        {
            if (_choices.Change(c => c with { NewerMap = value })) Raise();
        }
    }

    /// <summary>Makes every layer of the tiles anew, even where nothing changed; for this window only, not remembered.</summary>
    public bool Rebuild { get => _rebuild; set => Set(ref _rebuild, value); }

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
        var request = new SceneryObjectsRequest(xplane, output, _tools.Downloads, TreeLevel, NewerMap, [.. tiles.Select(t => t.Name)], Rebuild)
        {
            Meshes = [.. (await _findGround(tiles, cancellationToken).ConfigureAwait(true)).GroupBy(g => g.Value, g => g.Key.Name).Select(g => (g.Key, (IReadOnlyList<string>)[.. g]))],
        };
        _report.AddLog(FormattableString.Invariant($"Building the world objects of {tiles.Count:N0} tiles into {output} (OrthoLife_* packages), tree heights of level {TreeLevel}")
               + (request.NewerMap ? ", with the newest map" : "") + (request.Rebuild ? ", every layer anew" : ""));
        int built = 0, failed = 0;
        var downloads = new DownloadLine();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var progress = new Progress<WorkerMessage>(message =>
        {
            if (message.Kind == WorkerMessageKind.Built) built++;
            else if (message.Kind == WorkerMessageKind.Failed) failed++;
            if (message.DownloadState is { } state) _report.ShowDownloads(downloads.Add(state, clock.Elapsed));
            else OnMessage(message);
        });
        try
        {
            await _tools.Worker.RunAsync(request, progress, cancellationToken).ConfigureAwait(true);
        }
        finally
        {
            // Also after Stop: what was made by then is listed.
            IReadOnlyList<string> listed = new SceneryObjectsPacks(output).AddMissing();
            if (listed.Count > 0) _report.AddLog($"Listed in scenery_packs.ini: {string.Join(", ", listed)}.");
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
