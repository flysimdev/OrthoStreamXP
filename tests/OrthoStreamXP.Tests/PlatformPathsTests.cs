using OrthoStreamXP.Scenery;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Tests;

public sealed class PlatformPathsTests : IDisposable
{
    private readonly TempTree _tree = new();

    [Fact]
    public void Application_paths_are_stable_and_do_not_create_directories()
    {
        string home = _tree.PathOf("Malá data");
        DataPaths paths;
        if (OperatingSystem.IsMacOS())
        {
            var storage = new MacOsStorage(home);
            paths = storage.Paths;
            Assert.Equal(Path.Join(home, "Library", "Application Support", "OrthoStreamXP"), paths.Root);
            Assert.Equal(Path.Join(home, "Library", "Logs", "OrthoStreamXP"), paths.Logs);
            Assert.Throws<IOException>(RejectMissingHome);
            Assert.Equal(paths, storage.Paths);
        }
        else if (OperatingSystem.IsWindows())
        {
            var storage = new WindowsStorage(home);
            paths = storage.Paths;
            Assert.Equal(Path.Join(home, "OrthoStreamXP"), paths.Root);
            Assert.Equal(Path.Join(paths.Root, "logs"), paths.Logs);
            Assert.Equal(paths, storage.Paths);
        }
        else
        {
            throw new PlatformNotSupportedException();
        }

        Assert.False(Directory.Exists(home));
        Assert.Equal(Path.Join(AppPaths.Root, SettingsOptions.DefaultSettingsFile), AppPaths.Settings);
        Assert.Equal(Path.Join(AppPaths.Root, "history"), AppPaths.History);
    }

    [Fact]
    public void Root_contains_nested_path_but_similar_prefix_does_not()
    {
        var identity = new PathIdentity(StringComparison.Ordinal);
        Assert.True(identity.IsWithinOrEqual(_tree.Root, Path.GetPathRoot(_tree.Root)!));
        Assert.True(identity.SamePath(_tree.Root, _tree.PathOf("./")));
        Assert.False(identity.IsWithinOrEqual(_tree.Root + "-backup", _tree.Root));
    }

    [Fact]
    public void Unknown_case_policy_reports_possible_aliases()
    {
        var identity = new PathIdentity(path => new(path, null));
        Assert.Throws<IOException>(() => identity.SamePath(_tree.PathOf("Café"), _tree.PathOf("cafe\u0301")));
        Assert.False(identity.SamePath(_tree.PathOf("first"), _tree.PathOf("second")));
    }

    [Fact(Skip = "Requires Darwin filesystem semantics", SkipUnless = nameof(IsMac))]
    public void Darwin_resolves_symlinks_missing_descendants_and_existing_unicode_aliases()
    {
        if (!OperatingSystem.IsMacOS()) return;
        string sceneries = _tree.PathOf("X-Plane 12/Custom Scenery");
        string outside = _tree.PathOf("Café");
        Directory.CreateDirectory(sceneries);
        Directory.CreateDirectory(outside);
        Directory.CreateSymbolicLink(_tree.PathOf("inside"), sceneries);
        Directory.CreateSymbolicLink(Path.Join(sceneries, "outside"), outside);
        Directory.CreateSymbolicLink(_tree.PathOf("dangling"), _tree.PathOf("absent"));

        var storage = new MacOsStorage(_tree.Root);
        Assert.True(storage.SamePath(outside, _tree.PathOf("Cafe\u0301")));
        Assert.True(storage.SamePath(_tree.PathOf("inside/missing/child"), Path.Join(sceneries, "missing", "child")));
        Assert.True(SceneryPacks.IsInCustomScenery(_tree.PathOf("inside/missing"), _tree.PathOf("X-Plane 12")));
        Assert.False(SceneryPacks.IsInCustomScenery(Path.Join(sceneries, "outside", "missing"), _tree.PathOf("X-Plane 12")));
        Assert.Null(storage.FreeBytes(_tree.PathOf("dangling/child")));
        Assert.Null(storage.FreeBytes($"/Volumes/OrthoStreamXP-missing-{Guid.NewGuid():N}/cache"));
        Assert.True(storage.FreeBytes(_tree.PathOf("inside/missing")) > 0);

        Directory.CreateDirectory(_tree.PathOf("Case"));
        bool insensitive = Directory.Exists(_tree.PathOf("case"));
        Assert.Equal(insensitive, storage.SamePath(_tree.PathOf("Case/child"), _tree.PathOf("case/Child")));
    }

    [Fact]
    public void Mount_cannot_use_the_original_cache_root()
    {
        string source = Directory.CreateDirectory(_tree.PathOf("package")).FullName;
        string cache = _tree.PathOf("cache");
        var settings = TestSettings.Of([$"source = {source}", $"cache = {cache}", $"mountpoint = {cache}"]);

        var error = Assert.Throws<SettingsException>(() => MountSettings.FromValues(settings));
        Assert.Contains("source and cache", error.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(cache));
    }

    private static void RejectMissingHome()
    {
        if (OperatingSystem.IsMacOS()) _ = new MacOsStorage("");
    }

    public static bool IsMac => OperatingSystem.IsMacOS();
    public void Dispose() => _tree.Dispose();
}
