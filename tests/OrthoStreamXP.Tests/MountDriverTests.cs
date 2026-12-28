namespace OrthoStreamXP.Tests;

public sealed class MountDriverTests
{
    [Fact]
    public void Driver_messages_use_probe_details_and_reserve_restart_advice_for_Windows()
    {
        var help = new Uri("https://example.com");
        var info = new DriverInfo("Test Driver", false, help, null);
        Assert.Contains("Install Test Driver", MountDrivers.StatusText(info, windows: false, setup: true), StringComparison.Ordinal);
        Assert.DoesNotContain("Restart", MountDrivers.StatusText(info, windows: false, setup: true), StringComparison.Ordinal);
        Assert.Contains("Restart Windows", MountDrivers.StatusText(info, windows: true, setup: true), StringComparison.Ordinal);
        Assert.Equal("Wrong architecture", MountDrivers.StatusText(info with { Problem = "Wrong architecture" }, windows: false));
        Assert.Equal("Test Driver is installed.", MountDrivers.StatusText(info with { Installed = true }, windows: false));
    }

    [Fact]
    public void The_application_selects_its_platform_driver()
    {
        if (OperatingSystem.IsMacOS()) Assert.IsType<MacOsFuseMountDriver>(MountDrivers.Current);
        if (OperatingSystem.IsWindows()) Assert.Equal("WinFsp", MountDrivers.Current.Detect().Name);
    }
}
