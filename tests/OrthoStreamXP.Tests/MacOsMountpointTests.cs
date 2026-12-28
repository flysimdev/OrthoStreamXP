namespace OrthoStreamXP.Tests;

public sealed class MacOsMountpointTests
{
    [Fact]
    public void Mac_mount_planning_checks_the_mount_table_without_probing_the_candidate()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var tree = new TempTree();
        string absent = tree.PathOf("absent");
        Assert.False(MacOsStorage.HasMountAt(absent));
        MacOsStorage.CheckMountpoint(absent);
        Assert.False(Directory.Exists(absent));

        const string dataVolume = "/System/Volumes/Data";
        Assert.True(MacOsStorage.HasMountAt(dataVolume));
        var conflict = Assert.Throws<IOException>(() =>
        {
            if (OperatingSystem.IsMacOS()) MacOsStorage.CheckMountpoint(dataVolume);
        });
        Assert.Contains("must not already exist", conflict.Message, StringComparison.Ordinal);
    }
}
