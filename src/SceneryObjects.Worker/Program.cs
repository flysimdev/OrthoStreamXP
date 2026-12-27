using System.Diagnostics;
using System.Globalization;
using System.Text;
using OrthoLifeXP.Buildings;
using OrthoLifeXP.Canopy;
using OrthoLifeXP.Downloads;
using OrthoLifeXP.Dsf;
using OrthoLifeXP.Geo;
using OrthoLifeXP.Islands;
using OrthoLifeXP.Landmarks;
using OrthoLifeXP.Models;
using OrthoLifeXP.Osm;
using OrthoLifeXP.Overture;
using OrthoLifeXP.Packages;
using OrthoLifeXP.Water;
using OrthoStreamXP.Setup;

// sceneryobjects-build --xplane <folder> --out <folder> --downloads <folder> --canopy-level <0-3> [--newer-map] [--rebuild] [--lamps-everywhere] [--more-buildings <off|low|medium|high>] [--mesh <package>=<tile,tile...>]... <tile...>
// sceneryobjects-build --water <folder> --downloads <folder> [--newer-map] <tile...>
// Makes the tiles' OrthoLife_* packages in --out as OrthoLifeXP's "update" does, or with --rebuild as its "build" does (every layer
// anew, even where nothing changed), writing WorkerMessage lines. --lamps-everywhere puts lamps along every
// road and railway; without it tiles that had them lose them. --more-buildings adds buildings OpenStreetMap lacks, from Overture
// Maps; without it tiles that had them lose them. --mesh names a package whose DSFs are the ground of the tiles listed, such
// as photo tiles with corrected water, in place of X-Plane's own. With --water it makes only the tiles' water by the map, a file for each
// in that folder, for the photo tiles to be corrected by (OrthoGlobalXP's PackageOptions.WaterFolder). A line "stop" on its
// input, or the input closing (the window gone), stops it after the step under way. Exit code 0 when it ran to the end (tiles may
// have failed: their lines say so), 1 when it could not start or was stopped, 2 for wrong arguments.

Console.OutputEncoding = Encoding.UTF8;
using var stop = new CancellationTokenSource();
_ = Task.Run(() =>
{
    // The window holds the other end of the input: when it goes, so does this build.
    while (Console.In.ReadLine() is { } line && line.Trim() != "stop")
    {
    }
    stop.Cancel();
});

string? xplane = null, output = null, downloads = null, waterFolder = null;
int level = RuleFiles.DefaultCanopyLevel;
bool newerMap = false, rebuild = false, lampsEverywhere = false;
var moreBuildings = MoreBuildings.Off;
var tiles = new List<TileCoordinate>();
var meshes = new Dictionary<TileCoordinate, string>();
for (int i = 0; i < args.Length; i++)
{
    string Value() => ++i < args.Length ? args[i] : "";
    switch (args[i])
    {
        case "--xplane": xplane = Value(); break;
        case "--out": output = Value(); break;
        case "--downloads": downloads = Value(); break;
        case "--canopy-level":
            if (!int.TryParse(Value(), CultureInfo.InvariantCulture, out level) || level is < 0 or > CanopyStores.CoarsestLevel) return Fail($"--canopy-level is 0 to {CanopyStores.CoarsestLevel}", 2);
            break;
        case "--water": waterFolder = Value(); break;
        case "--mesh":
            string mesh = Value();
            int equals = mesh.LastIndexOf('=');
            foreach (string name in mesh[(equals + 1)..].Split(','))
            {
                if (equals < 1 || !TileCoordinate.TryParse(name, out TileCoordinate on)) return Fail("--mesh is a package and its tiles, such as C:\\Scenery\\OrthoGlobal_Europe_XP=+51+017,+51+018", 2);
                meshes[on] = mesh[..equals];
            }
            break;
        case "--newer-map": newerMap = true; break;
        case "--rebuild": rebuild = true; break;
        case "--lamps-everywhere": lampsEverywhere = true; break;
        case "--more-buildings":
            if (!Enum.TryParse(Value(), ignoreCase: true, out moreBuildings) || !Enum.IsDefined(moreBuildings)) return Fail("--more-buildings is off, low, medium or high", 2);
            break;
        default:
            if (!TileCoordinate.TryParse(args[i], out TileCoordinate tile)) return Fail($"{args[i]} is not a tile such as +51+017, nor an option", 2);
            tiles.Add(tile);
            break;
    }
}
if (downloads is null || tiles.Count == 0 || (waterFolder is null && (xplane is null || output is null)))
    return Fail("--xplane and --out (or --water), --downloads and at least one tile are needed", 2);

try
{
    using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
    client.DefaultRequestHeaders.UserAgent.ParseAdd("OrthoStreamXP");
    var lines = new LineProgress();
    var meter = new DownloadMeter();
    using var extracts = new OsmExtracts(client, downloads, meter);
    if (waterFolder is not null) return await MakeWaterAsync(waterFolder, tiles, extracts, newerMap, meter, lines, stop.Token);
    return await BuildObjectsAsync(client, extracts, meter, lines, xplane!, output!);
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    return Fail("Stopped.", 1);
}
catch (Exception ex) when (IsExpected(ex))
{
    return Fail(ex.Message, 1);
}

async Task<int> BuildObjectsAsync(HttpClient client, OsmExtracts extracts, DownloadMeter meter, LineProgress lines, string xplane, string output)
{
    var rules = new RuleFiles(CanopyLevel: level, LampsEverywhere: lampsEverywhere, MoreBuildings: moreBuildings);
    using var canopy = new CanopyStores(client, downloads, meter);
    ModelLibrary names = await ModelLibrary.LoadAsync(xplane, stop.Token);
    IslandSource? islands = IslandSource.IsAvailable(xplane) ? new IslandSource(xplane) : null;
    var recipes = new RecipeBook(names, l => canopy[l], islands, new ReadyLandmarkSource(xplane));
    using var footprints = new FootprintStore(client, downloads, meter);
    var builder = new TileBuilder(recipes, lines, footprints);
    // How far the downloads are, once a second while it changes, for the window's line under its progress bar.
    using var reporting = new CancellationTokenSource();
    Task reporter = ReportDownloadsAsync(meter, reporting.Token);
    // All kinds of download start now, the first tile's first, and go on while the library is written: the heights do not wait for its map.
    if (await recipes.UsesTreeHeightsAsync(rules.Landscape, stop.Token)) canopy[level].Start(tiles, lines);
    if (moreBuildings != MoreBuildings.Off) footprints.Start(tiles, lines);
    await extracts.StartAsync(tiles, newerMap, lines, stop.Token);
    // While they come, the library the tiles need is put in place.
    int written = await OwnLibrary.WriteAsync(output, xplane, stop.Token);
    if (written > 0) lines.Report(string.Create(CultureInfo.InvariantCulture, $"{OwnLibrary.PackageName}: {written:N0} files written"));
    foreach (TileCoordinate tile in tiles)
    {
        stop.Token.ThrowIfCancellationRequested();
        Write(new WorkerMessage(WorkerMessageKind.Waiting, tile.Name, ""));
        var watch = Stopwatch.StartNew();
        try
        {
            IReadOnlyList<string> files = await extracts.ForTileAsync(tile, newerMap, lines, stop.Token);
            Write(new WorkerMessage(WorkerMessageKind.Building, tile.Name, ""));
            RuleFiles onMesh = meshes.TryGetValue(tile, out string? package) ? rules with { Mesh = package } : rules;
            int changed = rebuild
                ? await builder.BuildAsync(output, tile, Layers.All, files, onMesh, stop.Token)
                : await builder.UpdateAsync(output, tile, Layers.All, files, onMesh, stop.Token);
            Write(new WorkerMessage(WorkerMessageKind.Built, tile.Name,
                string.Create(CultureInfo.InvariantCulture, $"done in {watch.Elapsed.TotalSeconds:F0} s, {changed} files changed")));
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Write(new WorkerMessage(WorkerMessageKind.Failed, tile.Name, ex.Message));
        }
    }
    await reporting.CancelAsync();
    await reporter;
    return 0;
}

static async Task<int> MakeWaterAsync(string folder, List<TileCoordinate> tiles, OsmExtracts extracts, bool newerMap, DownloadMeter meter, LineProgress lines, CancellationToken cancellationToken)
{
    using var reporting = new CancellationTokenSource();
    Task reporter = ReportDownloadsAsync(meter, reporting.Token);
    await extracts.StartAsync(tiles, newerMap, lines, cancellationToken);
    foreach (TileCoordinate tile in tiles)
    {
        Write(new WorkerMessage(WorkerMessageKind.Waiting, tile.Name, ""));
        try
        {
            IReadOnlyList<string> files = await extracts.ForTileAsync(tile, newerMap, lines, cancellationToken);
            Write(new WorkerMessage(WorkerMessageKind.Building, tile.Name, ""));
            Write(new WorkerMessage(WorkerMessageKind.Built, tile.Name, await WaterMaker.MakeAsync(folder, tile, files, cancellationToken)));
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Write(new WorkerMessage(WorkerMessageKind.Failed, tile.Name, ex.Message));
        }
    }
    await reporting.CancelAsync();
    await reporter;
    return 0;
}

static bool IsExpected(Exception ex) =>
    ex is IOException or InvalidDataException or HttpRequestException or DsfFormatException or ArgumentException or UnauthorizedAccessException;

static async Task ReportDownloadsAsync(DownloadMeter meter, CancellationToken cancellationToken)
{
    DownloadState last = default;
    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
    try
    {
        while (await timer.WaitForNextTickAsync(cancellationToken)) Report();
    }
    catch (OperationCanceledException)
    {
        // The build ended: the last state is said once more below.
    }
    Report();

    void Report()
    {
        DownloadState now = meter.Read();
        if (now == last || now.Files == 0) return;
        last = now;
        Write(WorkerMessage.Downloads(now));
    }
}

// Console.Out is synchronized: lines from the engine's threads come out whole.
static void Write(WorkerMessage message) => Console.Out.WriteLine(message.ToLine());

static int Fail(string message, int code)
{
    Console.Error.WriteLine(message);
    return code;
}

/// <summary>The engine's lines, written at once: <see cref="Progress{T}"/> would write them on other threads, out of order.</summary>
internal sealed class LineProgress : IProgress<string>
{
    public void Report(string value) => Console.Out.WriteLine(WorkerMessage.Log(value).ToLine());
}
