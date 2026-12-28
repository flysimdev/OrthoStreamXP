using OrthoGlobalXP.Geo;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Gui;

/// <summary>
/// The water of tiles by OpenStreetMap, which the photo tiles are corrected by: sceneryobjects-build.exe reads it from the maps the
/// world objects are made of, and leaves a file for each tile in <see cref="Folder"/>. A tile without one keeps X-Plane's own water.
/// </summary>
/// <param name="newerMap">Whether to ask for a newer map of the tiles: when the world objects of the same build do, for both to be of one map.</param>
internal sealed class MapWater(IBuildReport report, WorldObjectsTools tools, Func<IReadOnlyList<TileCoordinate>, bool> newerMap)
{
    /// <summary>Where the files are kept, beside the maps.</summary>
    public string Folder { get; } = Path.Join(tools.Downloads, "water");

    /// <summary>
    /// Makes the files that are missing or of another map, telling the page once of each tile. Whatever goes wrong is only logged, as
    /// the photo tiles can do without.
    /// </summary>
    /// <exception cref="OperationCanceledException">It was stopped.</exception>
    public async Task MakeAsync(IReadOnlyList<TileCoordinate> tiles, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tiles);
        var left = tiles.ToHashSet();
        var downloads = new DownloadLine();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var progress = new Progress<WorkerMessage>(message =>
        {
            if (message.DownloadState is { } state) report.ShowDownloads(downloads.Add(state, clock.Elapsed));
            else OnMessage(message, left);
        });
        try
        {
            await tools.Worker.RunAsync(new WaterRequest(Folder, tools.Downloads, newerMap(tiles), [.. tiles.Select(t => t.Name)]), progress, cancellationToken).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            report.AddLog($"The map's water could not be read: {ex.Message}", warning: true);
        }
        finally
        {
            report.ShowDownloads("");
        }
        foreach (TileCoordinate tile in left) report.TileDone(tile, MapTileState.None);
    }

    private void OnMessage(WorkerMessage message, HashSet<TileCoordinate> left)
    {
        if (message.Kind == WorkerMessageKind.Log || !TileCoordinate.TryParse(message.Tile, out TileCoordinate tile))
        {
            if (message.Text.Length > 0) report.AddLog(message.Text);
            return;
        }
        switch (message.Kind)
        {
            case WorkerMessageKind.Waiting:
                report.TileStarted(tile, "Waiting for the map of", building: false);
                return;
            case WorkerMessageKind.Building:
                report.TileStarted(tile, "Reading the water of");
                return;
            case WorkerMessageKind.Built:
                report.AddLog($"{tile.Name} water of the map: {message.Text}");
                break;
            default:
                report.AddLog($"{tile.Name} water of the map could not be read: {message.Text}", warning: true);
                break;
        }
        if (left.Remove(tile)) report.TileDone(tile, MapTileState.None);
    }
}
