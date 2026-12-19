using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Gui;

/// <summary>A new version of OrthoStreamXP or of an add-on, as the update window shows it before the person installs it.</summary>
internal sealed record UpdateOffer(string Title, string Heading, string Intro, string ConfirmLabel, IReadOnlyList<NoteBlock> Notes, string ReleasePage)
{
    /// <summary>A downloaded version of OrthoStreamXP itself.</summary>
    public static UpdateOffer ForApp(string version, string? currentVersion, string? notes) => new(
        "Update OrthoStreamXP",
        $"OrthoStreamXP {version} is ready to install",
        (currentVersion is null ? "" : $"You have {currentVersion}. ")
            + "OrthoStreamXP closes, installs the update and starts again. Your settings, cache and flight history stay.",
        "Update and restart", ReleaseNotes.Parse(notes), AppUpdates.ReleasePage(version));

    /// <summary>An add-on's newest release, to be put in place of the one installed.</summary>
    public static UpdateOffer ForAddon(Addon addon, InstalledAddon installed, AddonRelease release) => new(
        $"Update {addon.Name}",
        $"{addon.Name} {release.Version} is available",
        (installed.Version is null ? "The version you have is not known, as OrthoStreamXP did not install it. " : $"You have {installed.Version}. ")
            + (addon.Kind == AddonKind.Plugin
                ? "OrthoStreamXP downloads and installs the update for you. The plugin's settings in its folder stay. Close X-Plane first."
                : "OrthoStreamXP downloads the update and replaces the livery for you. Close X-Plane first."),
        "Update", ReleaseNotes.Parse(release.Notes), $"{addon.ProjectPage}/releases/tag/{Uri.EscapeDataString(release.Version)}");
}
