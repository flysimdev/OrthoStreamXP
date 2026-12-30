using System.Windows.Input;
using OrthoGlobalXP.Airports;
using OrthoGlobalXP.Geo;
using OrthoGlobalXP.Imagery;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Gui;

/// <summary>
/// The Build tab: for the tiles picked on the map it makes the photo tiles OrthoStreamXP streams (<see cref="Photos"/>), the world
/// objects from OpenStreetMap (<see cref="Objects"/>), or both, one after the other: the photo tiles take seconds each and are there
/// to fly while the objects, with their downloads, take longer. A tile shows as built when it has everything chosen. The setup shows
/// the same page with the photo tiles only.
/// </summary>
internal sealed class BuildSceneryViewModel : TileBuildViewModel, IBuildReport, IRoutePicker
{
    private readonly SavedChoices<SceneryBuildPreferences> _choices;
    /// <summary>The tiles each part has, as last read from its packages or told by its build.</summary>
    private readonly Dictionary<SceneryPart, HashSet<TileCoordinate>> _built = [];
    /// <summary>The tiles of this build a part failed at.</summary>
    private readonly HashSet<TileCoordinate> _failed = [];
    private SceneryPart? _building;

    /// <param name="xplane">The X-Plane folder of the settings; null while there is none.</param>
    /// <param name="packagesFolder">OrthoStreamXP's packages folder (base-packages); null while there is none.</param>
    /// <param name="setPackagesFolder">
    /// Sets OrthoStreamXP's packages folder, as Settings does (which may refuse it: <paramref name="packagesFolder"/> tells).
    /// </param>
    /// <param name="objects">What the world objects are made with; null to offer the photo tiles only.</param>
    /// <param name="http">Asks SimBrief for the flight plan; null to offer no picking by route.</param>
    /// <param name="openSimBriefSetting">Shows the setting the SimBrief username is typed in.</param>
    public BuildSceneryViewModel(MountController mount, Func<string?> xplane, Func<string?> packagesFolder, Action<string> setPackagesFolder,
        SceneryBuildPreferencesStore store, WorldObjectsTools? objects = null, HttpClient? http = null, Action? openSimBriefSetting = null)
        : base(mount, xplane, "Build Scenery")
    {
        _choices = new SavedChoices<SceneryBuildPreferences>(store);
        Photos = new PhotoTilesPart(this, mount, xplane, packagesFolder, setPackagesFolder, _choices,
            objects is null ? null : new MapWater(this, objects, tiles => Objects!.GetsNewerMap(tiles)), () => BuildObjects);
        Objects = objects is null ? null : new WorldObjectsPart(this, xplane, objects, Photos.FindGroundAsync);
        FlightRoute = http is null ? null : new FlightRoutePart(this, _choices, http, openSimBriefSetting);
        CheckMap = new RelayCommand(() => _ = Objects!.CheckMapAsync(), () => IsIdle && Objects is { IsCheckingMap: false, IsDeletingDownloads: false, CustomScenery: not null });
        PickOutdated = new RelayCommand(PickOutdatedTiles, () => IsIdle && Objects is { OutdatedTiles.Count: > 0 } && Map.AvailableCount > 0);
    }

    /// <summary>Looks which built tiles have a newer OpenStreetMap map.</summary>
    public ICommand CheckMap { get; }

    /// <summary>Picks the tiles <see cref="CheckMap"/> found, in place of those picked, and has the build get the newer map.</summary>
    public ICommand PickOutdated { get; }

    public PhotoTilesPart Photos { get; }

    /// <summary>The world objects; null where only photo tiles are offered.</summary>
    public WorldObjectsPart? Objects { get; }

    /// <summary>Picks the tiles along the SimBrief flight plan; null where it is not offered.</summary>
    public FlightRoutePart? FlightRoute { get; }

    /// <summary>There is something to choose between: the page shows a checkbox for each part.</summary>
    public bool HasChoice => Objects is not null;

    /// <summary>Make the photo tiles for streaming.</summary>
    public bool BuildPhotos
    {
        get => !HasChoice || _choices.Current.BuildPhotos;
        set => ChangeParts(_choices.Change(c => c with { BuildPhotos = value }));
    }

    /// <summary>Make the world objects; photo tiles made with them get OpenStreetMap's shores, from the same map.</summary>
    public bool BuildObjects
    {
        get => HasChoice && _choices.Current.BuildObjects;
        set => ChangeParts(_choices.Change(c => c with { BuildObjects = value }));
    }

    /// <summary>Asks for a choice when nothing is chosen; empty otherwise.</summary>
    public string ChoiceNote => Chosen.Count == 0 ? "Check tiles for streaming, world objects or both to build." : "";

    public override string FootNote => "Made from your own X-Plane installation, not for redistribution."
        + (HasChoice ? " Map data © OpenStreetMap contributors (ODbL), tree heights © Meta and World Resources Institute (CC BY 4.0)." : "");

    public override bool ShowStreetMap
    {
        get => _choices.Current.ShowStreetMap;
        set
        {
            if (_choices.Change(c => c with { ShowStreetMap = value })) Raise();
        }
    }

    public override bool ShowCities
    {
        get => _choices.Current.ShowCities;
        set
        {
            if (_choices.Change(c => c with { ShowCities = value })) Raise();
        }
    }

    /// <summary>While OrthoStreamXP runs, the photo tiles made are streamed from its next start.</summary>
    public override string RunningNote => Mount.IsStopped || !BuildPhotos ? "" : "OrthoStreamXP is running: the tiles you build now are streamed from its next start.";

    protected override IReadOnlyList<string> SavedPicks => _choices.Current.PickedTiles;

    protected override bool CanBuild => Chosen.Count > 0 && Objects is not ({ IsCheckingMap: true } or { IsDeletingDownloads: true }) && Chosen.All(p => p.CanBuild);

    /// <summary>Both kinds, or the one offered.</summary>
    private IEnumerable<SceneryPart> Parts => Objects is null ? [Photos] : [Photos, Objects];

    /// <summary>What a build makes, in its order.</summary>
    private IReadOnlyList<SceneryPart> Chosen => [.. Parts.Where(p => p == Photos ? BuildPhotos : BuildObjects)];

    public override void OnShown()
    {
        foreach (SceneryPart part in Parts) part.OnShown();
        base.OnShown();
    }

    public override void SaveChoices()
    {
        if (PicksRestored) _choices.Change(c => c with { PickedTiles = PickedTileNames });
    }

    bool IRoutePicker.CanPickRoute => IsIdle && Map.AvailableCount > 0;

    /// <summary>
    /// Picks the route's tiles that lack something chosen, in place of those picked: what was picked before would be built with
    /// them. With nothing left to build the picks stay.
    /// </summary>
    string IRoutePicker.PickRoute(IReadOnlySet<TileCoordinate> tiles)
    {
        RefreshBuiltTiles();
        TileCoordinate[] withScenery = [.. tiles.Where(Map.IsAvailable)];
        TileCoordinate[] missing = [.. withScenery.Where(t => Map.StateOf(t) != MapTileState.Built)];
        FrameTiles(withScenery);
        int built = withScenery.Length - missing.Length;
        if (missing.Length > 0)
        {
            Map.ClearSelection();
            Map.Select(missing, true);
        }
        string result = withScenery.Length == 0 ? "X-Plane has no scenery along the route."
            : missing.Length == 0 ? Invariant($"nothing to build, the route's tiles ({built:N0}) are built already.")
            : SelectionText + (built > 0 ? Invariant($", {built:N0} built already.") : ".");
        AddLog($"SimBrief route: {result}");
        return result;
    }

    void IBuildReport.ShowStatus(string text) => Status = text;

    void IBuildReport.ShowDownloads(string text) => DownloadText = text;

    void IBuildReport.AddLog(string line, bool warning) => AddLog(line, warning);

    void IBuildReport.BuiltTilesChanged() => RefreshBuiltTiles();

    void IBuildReport.TileStarted(TileCoordinate tile, string action, bool building)
    {
        if (building) Map.SetState(tile, MapTileState.Building);
        Status = Invariant($"{action} {tile.Name}… ({ProgressValue:N0} of {ProgressMaximum:N0} done)");
    }

    void IBuildReport.TileDone(TileCoordinate tile, MapTileState state)
    {
        if (state == MapTileState.Failed) _failed.Add(tile);
        else if (state == MapTileState.Built && _building is { } part) BuiltBy(part).Add(tile);
        Map.SetState(tile, _failed.Contains(tile) ? MapTileState.Failed : HasAllChosen(tile) ? MapTileState.Built : MapTileState.None);
        ProgressValue++;
    }

    /// <summary>With both kinds offered, which of them the tile has; and the package of its photo tile.</summary>
    protected override string HoverDetail(TileCoordinate tile)
    {
        string package = BuildPhotos ? $" · {Photos.PackageOf(tile)}" : "";
        if (!HasChoice || !Map.IsAvailable(tile)) return package;
        return string.Concat(Parts.Select(p => $" · {p.Name.ToLowerInvariant()} {(BuiltBy(p).Contains(tile) ? "built" : "not built")}")) + (BuildObjects ? Objects!.MapDetail(tile) : "") + package;
    }

    protected override void OnRunwaysChanged()
    {
        Photos.Runways = Runways;
        ShowAirportPreview();
        if (Runways is { Count: 0 }) AddLog("X-Plane's apt.dat was not found: no finer photos near airports.", warning: true);
    }

    protected override IEnumerable<TileCoordinate> FindBuiltTiles()
    {
        foreach (SceneryPart part in Parts) _built[part] = [.. part.FindBuiltTiles()];
        return Chosen.Count == 0 ? [] : BuiltBy(Chosen[0]).Where(HasAllChosen);
    }

    protected override string? CheckBeforeBuild() => Chosen.Select(p => p.CheckBeforeBuild()).FirstOrDefault(problem => problem is not null);

    protected override async Task RunBuildAsync(TileCoordinate[] tiles, CancellationToken cancellationToken)
    {
        IReadOnlyList<SceneryPart> parts = Chosen;
        ProgressMaximum = tiles.Length * parts.Sum(p => p.StepsPerTile);
        _failed.Clear();
        var results = new List<string>();
        try
        {
            foreach (SceneryPart part in parts)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Asked again for the second: X-Plane may have been started while the first was made.
                if (part.CheckBeforeBuild() is { } problem) throw new IOException(problem);
                _building = part;
                results.Add(await part.BuildAsync(tiles, cancellationToken).ConfigureAwait(true));
                Status = string.Join(" ", results);
            }
        }
        finally
        {
            _building = null;
        }
    }

    private void PickOutdatedTiles()
    {
        IReadOnlyList<TileCoordinate> tiles = Objects!.PickToUpdate();
        Map.ClearSelection();
        Map.Select(tiles, true);
        FrameTiles(tiles);
        AddLog(Invariant($"Picked {Map.Selected.Count:N0} tiles with a newer map: building them downloads it"));
    }

    private HashSet<TileCoordinate> BuiltBy(SceneryPart part) => _built.TryGetValue(part, out HashSet<TileCoordinate>? tiles) ? tiles : _built[part] = [];

    private bool HasAllChosen(TileCoordinate tile) => Chosen.All(p => BuiltBy(p).Contains(tile));

    /// <summary>What is made was changed: the map shows the tiles that have all of it.</summary>
    private void ChangeParts(bool changed)
    {
        if (!changed) return;
        Raise(nameof(BuildPhotos));
        Raise(nameof(BuildObjects));
        Raise(nameof(ChoiceNote));
        Raise(nameof(RunningNote));
        ShowAirportPreview();
        RefreshBuiltTiles();
        RelayCommand.Refresh();
    }

    /// <summary>The finer photos near airports on the map, when photo tiles are made.</summary>
    private void ShowAirportPreview()
    {
        try
        {
            AirportPreview = BuildPhotos && Runways is { Count: > 0 } runways
                ? new AirportZoomPreview(runways, SceneryBuildPreferences.AirportZoomOptions, SceneryBuildPreferences.Zoom)
                : null;
        }
        catch (ArgumentException ex)
        {
            AirportPreview = null;
            Status = ex.Message;
        }
    }
}
