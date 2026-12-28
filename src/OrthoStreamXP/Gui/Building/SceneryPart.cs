using OrthoGlobalXP.Geo;

namespace OrthoStreamXP.Gui;

/// <summary>
/// One kind of scenery the Build tab makes for the picked tiles, with its own settings card: the photo tiles
/// (<see cref="PhotoTilesPart"/>) or the world objects (<see cref="WorldObjectsPart"/>). The page chooses which of them a build makes.
/// </summary>
internal abstract class SceneryPart : ObservableObject
{
    /// <summary>What the page's texts call it, such as "Tiles for streaming".</summary>
    public abstract string Name { get; }

    /// <summary>Whether it has all it needs before Build can be pressed, such as a folder.</summary>
    public abstract bool CanBuild { get; }

    /// <summary>How often it tells the page that a tile is done with (<see cref="IBuildReport.TileDone"/>).</summary>
    public virtual int StepsPerTile => 1;

    /// <summary>The page is shown: the settings may have changed.</summary>
    public virtual void OnShown()
    {
    }

    /// <summary>The tiles it has already.</summary>
    public abstract IEnumerable<TileCoordinate> FindBuiltTiles();

    /// <summary>What keeps its build from starting, such as X-Plane running; null when it may start.</summary>
    public abstract string? CheckBeforeBuild();

    /// <summary>Builds the tiles in their order, telling the page of each; returns what came of it, in a sentence.</summary>
    /// <exception cref="OperationCanceledException">It was stopped.</exception>
    public abstract Task<string> BuildAsync(IReadOnlyList<TileCoordinate> tiles, CancellationToken cancellationToken);
}
