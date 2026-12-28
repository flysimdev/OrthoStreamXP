using OrthoGlobalXP.Geo;

namespace OrthoStreamXP.Gui;

/// <summary>What a <see cref="SceneryPart"/> tells the page it is on: its lines, and how far its build is.</summary>
internal interface IBuildReport
{
    /// <summary>The line beside the build button.</summary>
    void ShowStatus(string text);

    /// <summary>How far the downloads are, under the progress bar; empty for none.</summary>
    void ShowDownloads(string text);

    void AddLog(string line, bool warning = false);

    /// <summary>A tile waits for something (<paramref name="action"/>: "Waiting for the map of") or is being built ("Building").</summary>
    void TileStarted(TileCoordinate tile, string action, bool building = true);

    /// <summary>A tile is done with, once for each of the part's steps (<see cref="SceneryPart.StepsPerTile"/>): <paramref name="state"/> is None when it was neither built nor failed.</summary>
    void TileDone(TileCoordinate tile, MapTileState state);

    /// <summary>What the part has built may be other tiles now, such as after another folder was chosen.</summary>
    void BuiltTilesChanged();
}
