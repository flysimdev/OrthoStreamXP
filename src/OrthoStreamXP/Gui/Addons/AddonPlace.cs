using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Gui;

/// <summary>
/// One place an add-on card can install into, as its aircraft list shows it: a copy of a livery's aircraft (the default
/// Cessna 172 SP, a copy REP made), or X-Plane's plugins folder.
/// </summary>
/// <param name="Path">The folder of <see cref="AddonInstaller.Places"/>.</param>
/// <param name="Installed">The add-on's folder there, or null.</param>
internal sealed record AddonPlace(string Path, InstalledAddon? Installed)
{
    /// <summary>The aircraft's folder name (Cessna 172 SP, REP - Cessna 172 SP).</summary>
    public string Name => System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(Path));

    /// <summary>"REP - Cessna 172 SP · installed v1.0.0", for the aircraft list.</summary>
    public string Label => Name + Installed switch
    {
        null => " · not installed",
        { Version: null } => " · installed, not by OrthoStreamXP",
        { Version: { } version } => $" · installed {version}",
    };
}
