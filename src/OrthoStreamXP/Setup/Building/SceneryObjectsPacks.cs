using OrthoLifeXP.Landmarks;
using OrthoLifeXP.Models;
using OrthoLifeXP.Networks;
using OrthoLifeXP.Packages;
using OrthoStreamXP.Scenery;

namespace OrthoStreamXP.Setup;

/// <summary>
/// Lists the scenery-object packages (OrthoLife_*) in X-Plane's scenery_packs.ini, under *GLOBAL_AIRPORTS* and above everything
/// else, in the order they need: Landmarks and Details above Buildings, which hides the objects below it; Aerials, Ships and Paths
/// above Roads, which hides the networks below it. Only packages that are there and not listed yet are added; entries the person
/// moved or switched off stay as they are. X-Plane's own landmarks (<see cref="ReadyLandmarkSource.PackagePrefix"/>) are kept above
/// them all: Buildings would hide them, and has nothing in their places.
/// </summary>
internal sealed class SceneryObjectsPacks(string customScenery)
{
    private const string GlobalAirports = "*GLOBAL_AIRPORTS*";

    /// <summary>The packages from the highest priority down.</summary>
    public static IReadOnlyList<string> Order { get; } =
    [
        Layers.PackageOf(Layers.Landmarks), Layers.PackageOf(Layers.Details), Layers.PackageOf(Layers.Buildings), Layers.PackageOf(Layers.Forests),
        Layers.PackageOf(NetworkRules.Aerials), Layers.PackageOf(NetworkRules.Ships), Layers.PackageOf(NetworkRules.Paths), Layers.PackageOf(NetworkRules.Roads),
        OwnLibrary.PackageName,
    ];

    /// <summary>Adds the missing entries; the names of those added, highest first. None while there is no scenery_packs.ini (X-Plane lists new packages itself).</summary>
    public IReadOnlyList<string> AddMissing()
    {
        var list = new SceneryPackList(customScenery);
        var added = new List<string>();
        // From the highest down: each goes just under ours above it, the highest just under *GLOBAL_AIRPORTS* (first without it).
        string above = GlobalAirports;
        foreach (string package in Order)
        {
            if (!Directory.Exists(Path.Join(customScenery, package))) continue;
            string entry = EntryOf(package);
            if (list.AddBelow(entry, above)) added.Add(package);
            above = entry;
        }
        return added;
    }

    /// <summary>Moves X-Plane's own landmark packages that are below the first of ours to just above it. Returns the names of those moved.</summary>
    public IReadOnlyList<string> RaiseLandmarks()
    {
        var list = new SceneryPackList(customScenery);
        string? first = list.Read().FirstOrDefault(entry => Order.Any(package => entry.IsAt(EntryOf(package))))?.Path;
        return first is null ? [] : list.RaiseAbove(first, entry => entry.Name.StartsWith(ReadyLandmarkSource.PackagePrefix, StringComparison.OrdinalIgnoreCase));
    }

    public static string EntryOf(string package) => $"Custom Scenery/{package}/";
}
