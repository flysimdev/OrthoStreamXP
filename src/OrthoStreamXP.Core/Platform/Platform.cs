namespace OrthoStreamXP;

internal static class Platform
{
    public static PlatformServices Current { get; } = Create();

    private static PlatformServices Create()
    {
        if (OperatingSystem.IsWindows())
        {
            var storage = new WindowsStorage();
            var desktop = new WindowsDesktop(storage);
            return new(storage, desktop, new WindowsWindowFocus(desktop), new WindowsMetrics(), new WindowsInstanceFactory());
        }
        if (OperatingSystem.IsMacOS())
        {
            var storage = new MacOsStorage();
            var desktop = new MacOsDesktop(storage);
            return new(storage, desktop, new MacOsWindowFocus(desktop), new MacOsMetrics(), new MacOsInstanceFactory());
        }
        throw new PlatformNotSupportedException();
    }
}
