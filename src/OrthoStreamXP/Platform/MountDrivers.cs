namespace OrthoStreamXP;

internal static class MountDrivers
{
    internal static IMountDriver Current { get; } = Create();

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1859:Use concrete types when possible",
        Justification = "The Windows build selects between two implementations of the head's mount contract.")]
    private static IMountDriver Create()
    {
#if HAS_WINFSP
        if (OperatingSystem.IsWindows()) return new WinFspMountDriver();
#endif
        if (OperatingSystem.IsMacOS()) return new MacOsFuseMountDriver();
        throw new PlatformNotSupportedException("OrthoStreamXP mounts scenery on Windows and macOS.");
    }

    internal static string StatusText(DriverInfo driver, bool windows, bool setup = false)
    {
        if (driver.Installed) return $"{driver.Name} is installed.";
        if (driver.Problem is { } problem) return problem;
        if (!setup) return $"{driver.Name} is needed to show the scenery to X-Plane.";
        string restart = windows ? " Restart Windows before the first flight." : "";
        return $"Install {driver.Name} to show the scenery to X-Plane, then press Check again.{restart}";
    }
}
