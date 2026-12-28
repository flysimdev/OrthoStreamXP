namespace OrthoStreamXP;

internal static class MacOsFuseDiscovery
{
    private static readonly Uri FuseTHelp = new("https://github.com/macos-fuse-t/fuse-t/releases");
    private static readonly Uri MacFuseHelp = new("https://macfuse.github.io/");

    public static DriverInfo Detect()
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        try
        {
            var (backend, message) = MacOsFuseNative.Detect();
            return backend switch
            {
                1 => new("FUSE-T", true, FuseTHelp, null),
                2 => new("macFUSE", true, MacFuseHelp, null),
                _ => new("FUSE-T or macFUSE", false, FuseTHelp, message.Length == 0 ? null : message),
            };
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            return new("FUSE-T or macFUSE", false, FuseTHelp,
                $"The bundled macOS filesystem bridge could not load. Reinstall OrthoStreamXP for this Mac. {ex.Message}");
        }
    }
}
