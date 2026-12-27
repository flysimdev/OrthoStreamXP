using OrthoGlobalXP.Geo;
using OrthoLifeXP.Overture;
using OrthoStreamXP.Gui;
using OrthoStreamXP.Scenery;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Tests;

/// <summary>
/// The Build tab's world objects around the SceneryObjects engine: their choices, the tiles found built in Custom Scenery,
/// and the packages' entries in scenery_packs.ini.
/// </summary>
public sealed class SceneryObjectsTests : IDisposable
{
    private const string Header = "I\r\n1000 Version\r\nSCENERY\r\n\r\n";
    private readonly TempTree _tree = new();

    public void Dispose() => _tree.Dispose();

    private string XPlane => _tree.PathOf("X-Plane 12");

    private string CustomScenery => _tree.PathOf("X-Plane 12/Custom Scenery");

    private string FileText => File.ReadAllText(Path.Join(CustomScenery, "scenery_packs.ini"));

    private void WriteFile(string text) => _tree.WriteText("X-Plane 12/Custom Scenery/scenery_packs.ini", text);

    private void MakePackages(params string[] names)
    {
        foreach (string name in names) Directory.CreateDirectory(Path.Join(CustomScenery, name));
    }

    /// <summary>The Build tab with only the world objects switched on.</summary>
    private BuildSceneryViewModel ObjectsOnly(Func<string?> xplane, HttpMessageHandler? http = null) => new(new MountController(), xplane, () => _tree.PathOf("packages"), _ => { },
        new SceneryBuildPreferencesStore(_tree.PathOf("scenery-build.json")),
        new WorldObjectsTools(new SceneryObjectsPreferencesStore(_tree.PathOf("scenery-objects.json")), _tree.PathOf("downloads"), new SceneryObjectsWorker("missing.exe")) { Http = http })
    {
        BuildPhotos = false,
        BuildObjects = true,
    };

    [Fact]
    public async Task Tiles_with_a_newer_map_are_found_and_picked_in_place_of_the_others()
    {
        TileCoordinate old = new(51, 17), recent = new(51, 16), other = new(50, 14);
        PlayedGeofabrik.WriteBuilt(_tree, "X-Plane 12", (old, 100), (recent, 3));
        using var geofabrik = new PlayedGeofabrik();
        BuildSceneryViewModel model = ObjectsOnly(() => XPlane, geofabrik);
        model.Map.SetAvailable([old, recent, other]);
        model.Map.Select([other], true);
        Assert.False(model.PickOutdated.CanExecute(null));
        Assert.False(model.Objects!.GetsNewerMap([old]));

        await model.Objects.CheckMapAsync();

        Assert.False(model.Objects.GetsNewerMap([old]));
        Assert.Contains("2 of 2 built tiles have a newer map", model.Objects.MapCheckText, StringComparison.Ordinal);
        Assert.Contains("To pick: 1, 180 MB", model.Objects.MapCheckText, StringComparison.Ordinal);
        model.PickOutdated.Execute(null);
        Assert.Equal([old], model.Map.Selected);
        Assert.True(model.Objects.GetsNewerMap([old, other]));
        Assert.False(model.Objects.GetsNewerMap([recent, other]));

        model.Objects.MapAge = 0;
        Assert.Equal(2, model.Objects.OutdatedTiles.Count);
        Assert.Equal(0, geofabrik.Downloads);
    }

    [Fact]
    public async Task A_check_without_an_answer_says_so_and_can_be_repeated()
    {
        PlayedGeofabrik.WriteBuilt(_tree, "X-Plane 12", (new(51, 17), 100));
        using var geofabrik = new PlayedGeofabrik { Fails = true };
        BuildSceneryViewModel model = ObjectsOnly(() => XPlane, geofabrik);

        await model.Objects!.CheckMapAsync();

        Assert.Contains("could not be checked", model.Objects.MapCheckText, StringComparison.Ordinal);
        Assert.True(model.CheckMap.CanExecute(null));
        geofabrik.Fails = false;
        await model.Objects.CheckMapAsync();
        Assert.Contains("1 of 1 built tiles", model.Objects.MapCheckText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Downloads_are_deleted_by_kind_and_nothing_else_beside_them()
    {
        string[] maps = ["west-latest.osm.pbf", "east-latest.osm.pbf.part", "index-v1.json"], heights = ["canopy/a.canopy", "canopy-2/b.canopy"], buildings = ["overture/-23-044.footprints", "overture/-24-047.footprints.part"],
            others = ["overture/notes.txt", "water/+51+017.water", "notes.txt", "canopy-2/notes.txt", "canopy-old/c.canopy", "mine/other.osm.pbf"];
        foreach (string name in (string[])[.. maps, .. heights, .. buildings, .. others]) _tree.WriteText($"downloads/{name}", "12345");
        BuildSceneryViewModel model = ObjectsOnly(() => XPlane);
        DownloadedData map = model.Objects!.Downloaded.Single(d => d.Kind == DownloadKind.Maps), trees = model.Objects.Downloaded.Single(d => d.Kind == DownloadKind.TreeHeights),
            added = model.Objects.Downloaded.Single(d => d.Kind == DownloadKind.MissingBuildings);
        bool Exists(string name) => File.Exists(_tree.PathOf($"downloads/{name}"));
        Assert.False(map.AskDelete.CanExecute(null));
        await map.MeasureAsync();
        await trees.MeasureAsync();
        await added.MeasureAsync();

        map.AskDelete.Execute(null);
        Assert.True(map.Confirming);
        map.CancelDelete.Execute(null);
        Assert.All(maps, name => Assert.True(Exists(name)));

        await DeleteAsync(map);
        Assert.All(maps, name => Assert.False(Exists(name)));
        Assert.All([.. heights, .. buildings, .. others], name => Assert.True(Exists(name)));
        Assert.Equal("None", map.Detail);

        await DeleteAsync(trees);
        Assert.All(heights, name => Assert.False(Exists(name)));
        Assert.All([.. buildings, .. others], name => Assert.True(Exists(name)));

        await DeleteAsync(added);
        Assert.All(buildings, name => Assert.False(Exists(name)));
        Assert.All(others, name => Assert.True(Exists(name)));
        Assert.Contains(model.BuildLog, l => l.Contains("Downloaded tree heights: 2 files deleted", StringComparison.Ordinal));

        async Task DeleteAsync(DownloadedData data)
        {
            int lines = model.BuildLog.Count;
            data.Delete.Execute(null);
            for (int i = 0; i < 500 && model.BuildLog.Count == lines; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
            Assert.False(data.Deleting);
        }
    }

    [Fact]
    public void The_trees_start_at_level_2_and_the_choices_are_kept()
    {
        var store = new SceneryObjectsPreferencesStore(_tree.PathOf("scenery-objects.json"));
        Assert.Equal(2, store.Load().TreeLevel);
        Assert.False(store.Load().LampsEverywhere);

        store.Save(new SceneryObjectsPreferences { TreeLevel = 0, LampsEverywhere = true });
        SceneryObjectsPreferences read = store.Load();

        Assert.Equal(0, read.TreeLevel);
        Assert.True(read.LampsEverywhere);
    }

    [Fact]
    public void Buildings_the_map_lacks_are_off_until_chosen_and_the_choice_is_kept()
    {
        WorldObjectsPart objects = ObjectsOnly(() => XPlane).Objects!;
        Assert.Equal(MoreBuildings.Off, objects.MoreBuildings);
        Assert.Equal(Enum.GetValues<MoreBuildings>(), WorldObjectsPart.MoreBuildingsLevels.Select(l => l.Level));
        string before = objects.MoreBuildingsDetail;

        objects.MoreBuildings = MoreBuildings.Medium;

        Assert.NotEqual(before, objects.MoreBuildingsDetail);
        Assert.Equal(MoreBuildings.Medium, ObjectsOnly(() => XPlane).Objects!.MoreBuildings);
        Assert.Contains("\"Medium\"", File.ReadAllText(_tree.PathOf("scenery-objects.json")), StringComparison.Ordinal);
        // Choices from before there was one, and a number none has.
        _tree.WriteText("scenery-objects.json", """{ "TreeLevel": 1, "LampsEverywhere": true }""");
        Assert.Equal((MoreBuildings.Off, true), (ObjectsOnly(() => XPlane).Objects!.MoreBuildings, ObjectsOnly(() => XPlane).Objects!.LampsEverywhere));
        _tree.WriteText("scenery-objects.json", """{ "MoreBuildings": 9 }""");
        Assert.Equal(MoreBuildings.Off, ObjectsOnly(() => XPlane).Objects!.MoreBuildings);
    }

    [Fact]
    public void A_level_the_tab_does_not_offer_falls_back_to_the_default()
    {
        _tree.WriteText("scenery-objects.json", """{ "TreeLevel": 7 }""");
        var model = ObjectsOnly(() => XPlane);

        Assert.Equal(SceneryObjectsPreferences.DefaultTreeLevel, model.Objects!.TreeLevel);
        Assert.Equal([0, 1, 2, 3], WorldObjectsPart.TreeLevels.Select(l => l.Level));
    }

    [Fact]
    public void The_packages_go_into_Custom_Scenery_and_its_tiles_show_as_built()
    {
        _tree.WriteText("X-Plane 12/Custom Scenery/OrthoLife_Forests/Earth nav data/+50+010/+51+017.dsf", "");
        var model = ObjectsOnly(() => XPlane);
        model.Map.SetAvailable([new TileCoordinate(51, 17), new TileCoordinate(51, 16)]);

        model.RefreshBuiltTiles();

        Assert.Equal(CustomScenery, model.Objects!.CustomScenery);
        Assert.Equal(MapTileState.Built, model.Map.StateOf(new TileCoordinate(51, 17)));
        Assert.NotEqual(MapTileState.Built, model.Map.StateOf(new TileCoordinate(51, 16)));
    }

    [Fact]
    public void Without_an_X_Plane_folder_nothing_can_be_built()
    {
        var model = ObjectsOnly(() => null);
        model.Map.SetAvailable([new TileCoordinate(51, 17)]);
        model.Map.Select([new TileCoordinate(51, 17)], true);

        Assert.Null(model.Objects!.CustomScenery);
        Assert.False(model.Build.CanExecute(null));
    }

    [Fact]
    public void A_tile_is_built_when_it_has_everything_chosen()
    {
        _tree.WriteText("X-Plane 12/Custom Scenery/OrthoLife_Forests/Earth nav data/+50+010/+51+017.dsf", "");
        _tree.WriteText("X-Plane 12/Custom Scenery/OrthoLife_Forests/Earth nav data/+50+010/+51+016.dsf", "");
        _tree.WriteText("packages/OrthoGlobal_Europe_XP/Earth nav data/+50+010/+51+017.dsf", "");
        _tree.WriteText("packages/OrthoGlobal_Europe_XP/Earth nav data/+50+010/+51+018.dsf", "");
        TileCoordinate both = new(51, 17), objectsOnly = new(51, 16), photoOnly = new(51, 18);
        BuildSceneryViewModel model = ObjectsOnly(() => XPlane);
        model.Map.SetAvailable([both, objectsOnly, photoOnly]);
        TileCoordinate[] Built() => [.. new[] { objectsOnly, both, photoOnly }.Where(t => model.Map.StateOf(t) == MapTileState.Built)];

        model.RefreshBuiltTiles();
        Assert.Equal([objectsOnly, both], Built());
        model.BuildPhotos = true;
        Assert.Equal([both], Built());
        model.SetHover(photoOnly);
        Assert.Contains("tiles for streaming built · world objects not built", model.HoverText, StringComparison.Ordinal);
        model.BuildObjects = false;
        Assert.Equal([both, photoOnly], Built());
    }

    [Fact]
    public void Nothing_chosen_builds_nothing_and_the_choice_is_kept()
    {
        BuildSceneryViewModel model = ObjectsOnly(() => XPlane);
        model.Map.SetAvailable([new TileCoordinate(51, 17)]);
        model.Map.Select([new TileCoordinate(51, 17)], true);
        Assert.True(model.Build.CanExecute(null));
        Assert.Equal("", model.ChoiceNote);

        model.BuildObjects = false;

        Assert.False(model.Build.CanExecute(null));
        Assert.NotEqual("", model.ChoiceNote);
        SceneryBuildPreferences kept = new SceneryBuildPreferencesStore(_tree.PathOf("scenery-build.json")).Load();
        Assert.False(kept.BuildPhotos || kept.BuildObjects);
    }

    [Fact]
    public void Where_only_photo_tiles_are_offered_they_are_built_whatever_was_chosen_elsewhere()
    {
        var store = new SceneryBuildPreferencesStore(_tree.PathOf("scenery-build.json"));
        store.Save(new SceneryBuildPreferences { BuildPhotos = false, BuildObjects = true });

        var setup = new BuildSceneryViewModel(new MountController(), () => XPlane, () => _tree.PathOf("packages"), _ => { }, store);

        Assert.True(setup.BuildPhotos);
        Assert.False(setup.HasChoice || setup.BuildObjects);
    }

    [Fact]
    public void The_packages_are_listed_under_the_global_airports_in_the_order_they_need()
    {
        WriteFile(Header + "SCENERY_PACK Custom Scenery/EDDB Berlin/\r\nSCENERY_PACK *GLOBAL_AIRPORTS*\r\nSCENERY_PACK Custom Scenery/OrthoGlobal_Europe_XP/\r\n");
        MakePackages("OrthoLife_Roads", "OrthoLife_Buildings", "OrthoLife_Library", "OrthoLife_Landmarks");

        IReadOnlyList<string> added = new SceneryObjectsPacks(CustomScenery).AddMissing();

        Assert.Equal(["OrthoLife_Landmarks", "OrthoLife_Buildings", "OrthoLife_Roads", "OrthoLife_Library"], added);
        Assert.Equal(Header
            + "SCENERY_PACK Custom Scenery/EDDB Berlin/\r\nSCENERY_PACK *GLOBAL_AIRPORTS*\r\n"
            + "SCENERY_PACK Custom Scenery/OrthoLife_Landmarks/\r\nSCENERY_PACK Custom Scenery/OrthoLife_Buildings/\r\n"
            + "SCENERY_PACK Custom Scenery/OrthoLife_Roads/\r\nSCENERY_PACK Custom Scenery/OrthoLife_Library/\r\n"
            + "SCENERY_PACK Custom Scenery/OrthoGlobal_Europe_XP/\r\n", FileText);
    }

    [Fact]
    public void A_package_made_later_goes_between_those_listed_and_entries_the_person_changed_stay()
    {
        WriteFile(Header + "SCENERY_PACK *GLOBAL_AIRPORTS*\r\nSCENERY_PACK_DISABLED Custom Scenery/OrthoLife_Buildings/\r\nSCENERY_PACK Custom Scenery/OrthoLife_Roads/\r\n");
        MakePackages("OrthoLife_Buildings", "OrthoLife_Roads", "OrthoLife_Forests");

        IReadOnlyList<string> added = new SceneryObjectsPacks(CustomScenery).AddMissing();

        Assert.Equal(["OrthoLife_Forests"], added);
        Assert.Equal(Header + "SCENERY_PACK *GLOBAL_AIRPORTS*\r\nSCENERY_PACK_DISABLED Custom Scenery/OrthoLife_Buildings/\r\n"
            + "SCENERY_PACK Custom Scenery/OrthoLife_Forests/\r\nSCENERY_PACK Custom Scenery/OrthoLife_Roads/\r\n", FileText);
        Assert.Empty(new SceneryObjectsPacks(CustomScenery).AddMissing());
    }

    [Fact]
    public void X_Planes_own_landmarks_are_raised_above_the_world_objects_in_their_order_and_state()
    {
        WriteFile(Header + "SCENERY_PACK Custom Scenery/X-Plane Landmarks - Dubai/\r\nSCENERY_PACK *GLOBAL_AIRPORTS*\r\n"
            + "SCENERY_PACK_DISABLED Custom Scenery/OrthoLife_Landmarks/\r\nSCENERY_PACK Custom Scenery/OrthoLife_Buildings/\r\n"
            + "SCENERY_PACK Custom Scenery/X-Plane Landmarks - Chicago/\r\nSCENERY_PACK Custom Scenery/Other/\r\nSCENERY_PACK_DISABLED Custom Scenery/X-Plane Landmarks - New York/\r\n");

        Assert.Equal(["X-Plane Landmarks - Chicago", "X-Plane Landmarks - New York"], new SceneryObjectsPacks(CustomScenery).RaiseLandmarks());

        string raised = Header + "SCENERY_PACK Custom Scenery/X-Plane Landmarks - Dubai/\r\nSCENERY_PACK *GLOBAL_AIRPORTS*\r\n"
            + "SCENERY_PACK Custom Scenery/X-Plane Landmarks - Chicago/\r\nSCENERY_PACK_DISABLED Custom Scenery/X-Plane Landmarks - New York/\r\n"
            + "SCENERY_PACK_DISABLED Custom Scenery/OrthoLife_Landmarks/\r\nSCENERY_PACK Custom Scenery/OrthoLife_Buildings/\r\nSCENERY_PACK Custom Scenery/Other/\r\n";
        Assert.Equal(raised, FileText);
        Assert.Empty(new SceneryObjectsPacks(CustomScenery).RaiseLandmarks());
        Assert.Equal(raised, FileText);
    }

    [Fact]
    public void Without_world_objects_in_the_list_the_landmarks_stay_where_they_are()
    {
        WriteFile(Header + "SCENERY_PACK *GLOBAL_AIRPORTS*\r\nSCENERY_PACK Custom Scenery/X-Plane Landmarks - Chicago/\r\n");

        Assert.Empty(new SceneryObjectsPacks(CustomScenery).RaiseLandmarks());
    }

    [Fact]
    public void Global_airports_last_still_has_the_packages_under_it()
    {
        WriteFile(Header + "SCENERY_PACK Custom Scenery/KSEA/\r\nSCENERY_PACK *GLOBAL_AIRPORTS*\r\n");
        MakePackages("OrthoLife_Library");

        new SceneryObjectsPacks(CustomScenery).AddMissing();

        Assert.Equal(Header + "SCENERY_PACK Custom Scenery/KSEA/\r\nSCENERY_PACK *GLOBAL_AIRPORTS*\r\nSCENERY_PACK Custom Scenery/OrthoLife_Library/\r\n", FileText);
    }

    [Fact]
    public void Add_below_an_entry_not_listed_puts_it_first()
    {
        WriteFile(Header + "SCENERY_PACK Custom Scenery/KSEA/\r\n");

        Assert.True(new SceneryPackList(CustomScenery).AddBelow("Custom Scenery/New/", "*GLOBAL_AIRPORTS*"));
        Assert.False(new SceneryPackList(CustomScenery).AddBelow("Custom Scenery/New/", "Custom Scenery/KSEA/"), "listed already");

        Assert.Equal(Header + "SCENERY_PACK Custom Scenery/New/\r\nSCENERY_PACK Custom Scenery/KSEA/\r\n", FileText);
    }
}
