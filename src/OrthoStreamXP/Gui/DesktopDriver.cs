namespace OrthoStreamXP.Gui;

/// <summary>The shared non-mounting backend check, presented to the window.</summary>
internal sealed record DesktopDriver(bool Available, string DisplayName, string Status, string Remediation, Uri DownloadUri)
{
    public string DownloadLabel => DisplayName == "FUSE-T or macFUSE" ? "Get FUSE-T" : $"Get {DisplayName}";

    public static DesktopDriver Probe(IMountDriver? driver = null)
    {
        DriverInfo info = (driver ?? MountDrivers.Current).Detect();
        bool windows = OperatingSystem.IsWindows();
        return new DesktopDriver(info.Installed, info.Name, MountDrivers.StatusText(info, windows),
            MountDrivers.StatusText(info, windows, setup: true), info.Help);
    }
}
