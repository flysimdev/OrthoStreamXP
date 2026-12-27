using OrthoStreamXP.Gui;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Tests;

public sealed partial class SceneryBuildTests
{
    [Fact]
    public void Stream_from_here_makes_the_build_folder_OrthoStreamXPs_packages_folder()
    {
        string? packages = _tree.PathOf("streamed");
        string built = _tree.PathOf("built");
        var store = new SceneryBuildPreferencesStore(_tree.PathOf("scenery-build.json"));
        store.Save(new SceneryBuildPreferences { TargetFolder = built });
        var model = new BuildSceneryViewModel(new MountController(), () => null, () => packages, folder => packages = folder, store, new TestFolderPicker());
        Assert.False(model.IsPackagesFolder);
        Assert.True(model.StreamFromTarget.CanExecute(null));

        model.StreamFromTarget.Execute(null);

        Assert.Equal(built, packages);
        Assert.True(model.IsPackagesFolder);
        Assert.Equal(built, model.TargetFolder);
        Assert.Equal("", model.TargetNote);
        Assert.False(model.StreamFromTarget.CanExecute(null));
    }

    [Fact]
    public void Stream_from_here_keeps_the_build_folder_when_Settings_refuses_it()
    {
        string packages = _tree.PathOf("streamed");
        string built = _tree.PathOf("built");
        var store = new SceneryBuildPreferencesStore(_tree.PathOf("scenery-build.json"));
        store.Save(new SceneryBuildPreferences { TargetFolder = built });
        var model = new BuildSceneryViewModel(new MountController(), () => null, () => packages, _ => { }, store, new TestFolderPicker());

        model.StreamFromTarget.Execute(null);

        Assert.Equal(built, model.TargetFolder);
        Assert.False(model.IsPackagesFolder);
        Assert.Contains("cannot be the scenery packages folder", model.Status, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"C:\X\Packages", @"c:\x\packages", true)]
    [InlineData(@"C:\X\Packages", @"C:\X\Other", false)]
    [InlineData("", @"C:\X", false)]
    public void Windows_packages_paths_keep_their_drive_and_case_policy(string a, string b, bool same)
    {
        Assert.Equal(same, OperatingSystem.IsWindows() ? BuildSceneryViewModel.SamePath(a, b)
            : BuildSceneryViewModel.SamePath(a.Length == 0 ? "" : _tree.PathOf("Packages"),
                _tree.PathOf(same ? "Packages" : "Other") + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void The_target_follows_a_changed_packages_folder_after_it_is_accepted()
    {
        string packages = _tree.PathOf("streamed");
        string built = _tree.PathOf("built");
        var store = new SceneryBuildPreferencesStore(_tree.PathOf("scenery-build.json"));
        store.Save(new SceneryBuildPreferences { TargetFolder = built });
        using var mount = new MountController();
        var model = new BuildSceneryViewModel(mount, () => null, () => packages, folder => packages = folder, store, new TestFolderPicker());

        model.StreamFromTarget.Execute(null);
        packages = _tree.PathOf("changed");

        Assert.Equal(packages, model.TargetFolder);
        Assert.False(model.StreamFromTarget.CanExecute(null));
    }
}
