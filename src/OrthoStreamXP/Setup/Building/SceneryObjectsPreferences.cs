using OrthoLifeXP.Overture;

namespace OrthoStreamXP.Setup;

/// <summary>
/// The world objects' own choices on the Build tab: how fine the tree heights are, whether every road and railway
/// gets lamps, and how many of the buildings OpenStreetMap lacks are added. Where the packages go is not a choice: X-Plane's Custom Scenery.
/// </summary>
internal sealed record SceneryObjectsPreferences
{
    /// <summary>The level of tree heights a build starts with: 4.8 m pixels at the equator, a ninth of level 0's download.</summary>
    public const int DefaultTreeLevel = 2;

    /// <summary>How fine the tree heights are, 0 (finest) to 3: the engine's canopy level.</summary>
    public int TreeLevel { get; init; } = DefaultTreeLevel;

    /// <summary>Lamps along every road and railway, and not only where the map says they are lit or houses stand.</summary>
    public bool LampsEverywhere { get; init; }

    /// <summary>How many of the buildings OpenStreetMap lacks are added from Overture Maps; none unless chosen.</summary>
    public MoreBuildings MoreBuildings { get; init; }
}

/// <summary>Keeps the world objects' choices in <c>%LOCALAPPDATA%\OrthoStreamXP\scenery-objects.json</c>.</summary>
internal sealed class SceneryObjectsPreferencesStore(string path) : ChoicesStore<SceneryObjectsPreferences>(path, "world objects")
{
    public static string DefaultPath => Path.Join(AppPaths.Root, "scenery-objects.json");
}
