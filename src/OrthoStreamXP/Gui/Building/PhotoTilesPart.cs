using System.Windows.Input;
using OrthoGlobalXP.Airports;
using OrthoGlobalXP.Building;
using OrthoGlobalXP.Geo;
using OrthoGlobalXP.Regions;
using OrthoGlobalXP.Scenery;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Gui;

/// <summary>
/// The photo tiles OrthoStreamXP streams onto, made from X-Plane's own Global Scenery (OrthoGlobalXP's engine). Each tile goes into
/// its continent's package (OrthoGlobal_Europe_XP, OrthoGlobal_NorthAmerica_XP…, unlike the downloaded OrthoStream_Eur…) in the
/// chosen folder, its roads, forests and buildings into OrthoGlobal_Overlays_XP beside them. OrthoStreamXP streams them from its
/// next start when the folder is its packages folder.
/// </summary>
internal sealed class PhotoTilesPart : SceneryPart
{
    private readonly IBuildReport _report;
    private readonly MountController _mount;
    private readonly Func<string?> _xplane, _packagesFolder;
    private readonly Action<string> _setPackagesFolder;
    private readonly SavedChoices<SceneryBuildPreferences> _choices;
    private readonly MapWater? _water;
    private readonly Func<bool> _correctWater;
    /// <summary>The tiles of this build that are to have the map's water.</summary>
    private HashSet<TileCoordinate> _withMapWater = [];
    private int _ownWater;

    /// <param name="xplane">The X-Plane folder of the settings; null while there is none.</param>
    /// <param name="packagesFolder">OrthoStreamXP's packages folder (base-packages); null while there is none.</param>
    /// <param name="setPackagesFolder">
    /// Sets OrthoStreamXP's packages folder, as Settings does (which may refuse it: <paramref name="packagesFolder"/> tells).
    /// </param>
    /// <param name="water">Makes the tiles' water by OpenStreetMap; null where that is not offered.</param>
    /// <param name="correctWater">Whether a build corrects the water: when it makes the world objects too, of the same map.</param>
    public PhotoTilesPart(IBuildReport report, MountController mount, Func<string?> xplane, Func<string?> packagesFolder,
        Action<string> setPackagesFolder, SavedChoices<SceneryBuildPreferences> choices, MapWater? water, Func<bool> correctWater)
    {
        _report = report;
        _mount = mount;
        _xplane = xplane;
        _packagesFolder = packagesFolder;
        _setPackagesFolder = setPackagesFolder;
        _choices = choices;
        _water = water;
        _correctWater = correctWater;
        BrowseTarget = new RelayCommand(BrowseTargetFolder);
        StreamFromTarget = new RelayCommand(MakeTargetThePackagesFolder, () => _mount.IsStopped && TargetFolder.Length > 0 && !IsPackagesFolder);
        OpenTarget = new RelayCommand(() => Shell.Open(TargetFolder), () => Directory.Exists(TargetFolder));
        _mount.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MountController.State)) Raise(nameof(TargetNote));
        };
    }

    /// <summary>A build ended with tiles of the packages in this folder (built now or up to date already).</summary>
    public event EventHandler<string>? TilesBuilt;

    public ICommand BrowseTarget { get; }
    /// <summary>Makes the target folder OrthoStreamXP's packages folder (Settings), so it streams what is built there.</summary>
    public ICommand StreamFromTarget { get; }
    public ICommand OpenTarget { get; }

    public override string Name => "Tiles for streaming";

    /// <summary>X-Plane's runways, once read: the photos are finer near them.</summary>
    public IReadOnlyList<Runway>? Runways { get; set; }

    /// <summary>The folder the packages are made in: the one chosen, else OrthoStreamXP's packages folder.</summary>
    public string TargetFolder => _choices.Current.TargetFolder ?? _packagesFolder() ?? "";

    /// <summary>The target is OrthoStreamXP's packages folder, so it streams the packages made there.</summary>
    public bool IsPackagesFolder => _packagesFolder() is { } packages && SamePath(packages, TargetFolder);

    /// <summary>A warning when OrthoStreamXP would not stream what is made in the target.</summary>
    public string TargetNote => TargetFolder.Length == 0
        ? "Choose a folder to build your packages in."
        : IsPackagesFolder ? ""
        : "OrthoStreamXP will not stream the packages built here: its scenery packages folder is a different folder. "
          + "Press \"Stream from here\" to make it this one"
          + (_mount.IsStopped ? "." : " (stop streaming first).");

    /// <summary>The tiles get OpenStreetMap's shores.</summary>
    public bool CorrectsWater => _water is not null && _correctWater();

    /// <summary>With corrected water, the map is read first.</summary>
    public override int StepsPerTile => CorrectsWater ? 2 : 1;

    public override bool CanBuild => TargetFolder.Length > 0;

    /// <summary>The package a tile goes into.</summary>
    public string PackageOf(TileCoordinate tile) => SceneryBuildPreferences.ToPackageOptions(TargetFolder).PackageNameOf(Continent.Of(tile));

    public override void OnShown() => RaiseTarget();

    public override IEnumerable<TileCoordinate> FindBuiltTiles() =>
        TargetFolder.Length > 0 ? PackageTiles.Find(new PackageOptions { OutputFolder = TargetFolder }) : [];

    public override string? CheckBeforeBuild()
    {
        try
        {
            SceneryBuildPreferences.ToPackageOptions(TargetFolder).Validate();
            return _xplane() is null ? "Choose your X-Plane folder in Settings first." : null;
        }
        catch (ArgumentException ex)
        {
            return ex.Message;
        }
    }

    public override async Task<string> BuildAsync(IReadOnlyList<TileCoordinate> tiles, CancellationToken cancellationToken)
    {
        MapWater? water = CorrectsWater ? _water : null;
        // Tiles that have the map's water keep it in a build without the world objects: those made before stand on it.
        _withMapWater = water is not null ? tiles.ToHashSet() : (await FindGroundAsync(tiles, cancellationToken).ConfigureAwait(true)).Keys.ToHashSet();
        PackageOptions options = SceneryBuildPreferences.ToPackageOptions(TargetFolder, _withMapWater.Count > 0 ? _water?.Folder : null);
        var scenery = new GlobalScenery(_xplane() ?? throw new DirectoryNotFoundException("Choose your X-Plane folder in Settings first."));
        string continents = string.Join(", ", tiles.GroupBy(Continent.Of).OrderBy(g => g.Key.Name, StringComparer.Ordinal)
            .Select(g => FormattableString.Invariant($"{g.Count():N0} in {options.PackageNameOf(g.Key)}")));
        _report.AddLog(FormattableString.Invariant($"Building {tiles.Count:N0} tiles for streaming, {options.Workers} at once, into {options.OutputFolder}: {continents} (ZL{options.Imagery.Zoom}")
               + (options.AirportZoom is { } airports ? $", {airports}" : "") + ", "
               + (options.KeepOverlays ? $"X-Plane's roads, forests and buildings into {options.OverlayPackageName}" : "without X-Plane's roads, forests and buildings")
               + (water is null ? "" : ", water by OpenStreetMap") + ")");
        if (water is not null) await water.MakeAsync(tiles, cancellationToken).ConfigureAwait(true);
        _ownWater = 0;
        var progress = new Progress<TileProgress>(OnProgress);
        var builder = new PackageBuilder(scenery, options, Runways is { Count: > 0 } runways ? runways : null);
        BuildSummary summary = await Task.Run(() => builder.BuildAsync(tiles, progress, cancellationToken), CancellationToken.None).ConfigureAwait(true);
        string result = FormattableString.Invariant($"{(summary.Cancelled ? "stopped" : "done")} in {summary.Elapsed:hh\\:mm\\:ss}: {summary.Built:N0} built, {summary.UpToDate:N0} up to date, ")
                        + FormattableString.Invariant($"{summary.Failed:N0} failed, {summary.NoSource:N0} without X-Plane scenery")
                        + (_ownWater > 0 ? FormattableString.Invariant($", {_ownWater:N0} with X-Plane's own water.") : ".");
        _report.AddLog($"{Name} {result}", warning: summary.Failed > 0);
        if (summary.Built + summary.UpToDate > 0) TilesBuilt?.Invoke(this, options.OutputFolder);
        if (summary.Built > 0 && IsPackagesFolder)
            _report.AddLog(_mount.IsStopped
                ? "Start OrthoStreamXP (before X-Plane) to stream the new tiles."
                : "Stop and start OrthoStreamXP (with X-Plane closed) so it mounts the new tiles.");
        return $"{Name} {result}";
    }

    /// <summary>
    /// The packages in the target folder that have some of these tiles with the map's water: the world objects are placed on that ground,
    /// or houses would stand in the new water and none where X-Plane has it wrongly.
    /// </summary>
    public async Task<IReadOnlyDictionary<TileCoordinate, string>> FindGroundAsync(IReadOnlyCollection<TileCoordinate> tiles, CancellationToken cancellationToken) =>
        TargetFolder.Length == 0 ? new Dictionary<TileCoordinate, string>()
        : await PackageTiles.FindWithMapWaterAsync(new PackageOptions { OutputFolder = TargetFolder }, tiles, cancellationToken).ConfigureAwait(true);

    internal static bool SamePath(string a, string b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        try
        {
            return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private void OnProgress(TileProgress p)
    {
        switch (p.State)
        {
            case TileState.Building:
                _report.TileStarted(p.Tile, "Building the tile for streaming");
                return;
            case TileState.Built:
                _report.AddLog(FormattableString.Invariant($"{p.Tile.Name} tile for streaming built in {p.Elapsed.TotalSeconds:F1} s: {p.Message}"));
                if (p.WaterProblem is { } problem && _withMapWater.Contains(p.Tile))
                {
                    _ownWater++;
                    _report.AddLog($"{p.Tile.Name} keeps X-Plane's own water: {problem}", warning: true);
                }
                _report.TileDone(p.Tile, MapTileState.Built);
                return;
            case TileState.Failed:
                _report.AddLog($"{p.Tile.Name} tile for streaming failed: {p.Message}", warning: true);
                _report.TileDone(p.Tile, MapTileState.Failed);
                return;
            default:
                _report.AddLog($"{p.Tile.Name} tile for streaming: {p.Message}");
                _report.TileDone(p.Tile, MapTileState.None);
                return;
        }
    }

    private void SetTarget(string? folder)
    {
        _choices.Change(c => c with { TargetFolder = folder });
        RaiseTarget();
        RelayCommand.Refresh();
        _report.BuiltTilesChanged();
    }

    private void RaiseTarget()
    {
        Raise(nameof(TargetFolder));
        Raise(nameof(IsPackagesFolder));
        Raise(nameof(TargetNote));
    }

    private void MakeTargetThePackagesFolder()
    {
        string folder = TargetFolder;
        _setPackagesFolder(folder);
        bool taken = _packagesFolder() is { } packages && SamePath(packages, folder);
        // Once it is "the packages folder", the target follows a later change of it in Settings (as a folder chosen here would not).
        SetTarget(taken ? null : folder);
        string result = taken
            ? $"OrthoStreamXP's scenery packages folder is now {folder}: it streams the packages built here."
            : $"{folder} cannot be the scenery packages folder: choose X-Plane's folder first, and keep this folder out of X-Plane's Custom Scenery.";
        _report.ShowStatus(result);
        _report.AddLog(result, warning: !taken);
    }

    private void BrowseTargetFolder()
    {
        if (Shell.PickFolder("Folder the scenery packages are made in (OrthoStreamXP's packages folder)", TargetFolder) is not { } folder) return;
        // The packages folder itself is kept as "the packages folder", so it follows a change of it in Settings.
        SetTarget(_packagesFolder() is { } packages && SamePath(packages, folder) ? null : folder);
    }
}
