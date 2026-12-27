using OrthoStreamXP.Scenery;

namespace OrthoStreamXP.Setup;

/// <summary>Finds what OrthoStreamXP works with on this PC (WinFsp, X-Plane) and checks the scenery packages folder the person chose.</summary>
internal static class SystemCheck
{
    public const string WinFspDownload = "https://winfsp.dev/rel/";

    /// <summary>Whether WinFsp (the driver that shows the scenery to X-Plane) is installed.</summary>
    public static bool WinFspInstalled() => OperatingSystem.IsWindows() && WindowsDriver.IsInstalled();

    /// <summary>An X-Plane folder: it has the Custom Scenery folder packages are mounted in.</summary>
    public static bool IsXPlaneFolder(string? folder) =>
        !string.IsNullOrWhiteSpace(folder) && Directory.Exists(Path.Join(folder, "Custom Scenery"));

    /// <summary>X-Plane 12 installs: the ones its installer recorded, then the usual places.</summary>
    public static IReadOnlyList<string> FindXPlaneFolders() => Platform.Current.Desktop.FindXPlaneFolders();

    /// <summary>The scenery packages (folders with Earth nav data) in a folder, by name; none when it cannot be read.</summary>
    public static IReadOnlyList<string> PackagesIn(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return [];
        try
        {
            return [.. SceneryPacks.FindPackages(folder, out _).Select(Path.GetFileName).OfType<string>()];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Why a scenery packages folder in X-Plane's Custom Scenery is refused, and where the packages go instead.</summary>
    public const string InCustomSceneryExplanation =
        "Your scenery packages must not be in X-Plane's Custom Scenery folder. OrthoStreamXP puts each package into Custom Scenery " +
        "itself while it runs, so packages kept there would be in X-Plane twice. " +
        "Move the package folders outside X-Plane and choose their new location as your scenery packages folder.";

    /// <summary>Why the X-Plane folder is needed before the scenery packages folder.</summary>
    public const string XPlaneFirstExplanation =
        "Choose your X-Plane 12 folder first: OrthoStreamXP needs it to check that your scenery packages are not in its Custom Scenery folder.";

    /// <summary>
    /// A scenery packages folder that is the Custom Scenery folder of the X-Plane in <paramref name="xplane"/> or inside it:
    /// it cannot be used. Without an X-Plane folder there is nothing to check against (see <see cref="XPlaneFirstExplanation"/>).
    /// </summary>
    public static bool IsInCustomScenery(string? folder, string? xplane)
    {
        if (string.IsNullOrWhiteSpace(folder) || !IsXPlaneFolder(xplane)) return false;
        try
        {
            return SceneryPacks.IsInCustomScenery(folder, xplane!);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            return false; // not a usable path: the packages check reports it
        }
    }

    /// <summary>
    /// Package names that already have a folder in X-Plane's Custom Scenery. A mount cannot replace one: usually
    /// another program still shows the package there.
    /// </summary>
    public static IReadOnlyList<string> TakenInCustomScenery(string? xplane, IEnumerable<string> packages) =>
        IsXPlaneFolder(xplane) ? [.. packages.Where(p => Path.Exists(Path.Join(xplane, "Custom Scenery", p)))] : [];

    /// <summary>X-Plane's executable or application bundle in its installation folder.</summary>
    public static string? XPlaneProgram(string? folder) => Platform.Current.Desktop.XPlaneProgram(folder);

    public static void StartXPlane(string program, string? arguments = null) =>
        Platform.Current.Desktop.StartXPlane(program, arguments);

    public static IReadOnlyList<Simulator>? RunningXPlane() => Platform.Current.Desktop.Running();

    public static bool? IsXPlaneRunning() => RunningXPlane() is { } running ? running.Count > 0 : null;

    /// <summary>Free space on the drive of a folder (the folder itself need not exist yet).</summary>
    public static long? FreeBytes(string? folder) => Platform.Current.Storage.FreeBytes(folder);

    /// <summary>
    /// The cache the setup suggests. One folder holds both, by choice not by need:
    /// <c>OrthoStreamXP\Base Packages</c> and <c>OrthoStreamXP\Cache</c>. So the cache goes beside the base packages
    /// folder; before one is chosen (or for a drive's root) it is <c>OrthoStreamXP\Cache</c> in the user's home folder.
    /// </summary>
    public static string SuggestedCacheFolder(string? basePackages)
    {
        if (!string.IsNullOrWhiteSpace(basePackages) && Path.IsPathFullyQualified(basePackages)
            && Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(basePackages)) is { Length: > 0 } parent)
            return Path.Join(parent, CacheFolderName);
        return Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OrthoStreamXP", CacheFolderName);
    }

    /// <summary>The name of the cache folder the setup suggests, beside "Base Packages".</summary>
    public const string CacheFolderName = "Cache";

    /// <summary>
    /// Where the setup installs downloaded mesh regions for someone who has no scenery packages folder yet:
    /// <c>OrthoStreamXP\Base Packages</c> in the user's home folder, beside the cache it suggests.
    /// </summary>
    public static string SuggestedPackagesFolder() =>
        Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OrthoStreamXP", "Base Packages");
}
