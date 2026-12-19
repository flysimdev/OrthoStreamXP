namespace OrthoStreamXP.Setup;

/// <summary>An installed add-on whose repository has another release than the one installed.</summary>
internal sealed record AddonUpdate(string Name, string Installed, string Available);

/// <summary>
/// Finds the installed add-ons with a newer release. Only those OrthoStreamXP installed: the version of one put there by
/// hand is unknown. GitHub's releases are asked for only when there is such an add-on.
/// </summary>
internal sealed class AddonUpdates(AddonReleases releases, AddonInstaller installer)
{
    public async Task<IReadOnlyList<AddonUpdate>> FindAsync(IReadOnlyList<Addon> addons, CancellationToken cancel)
    {
        List<(Addon Addon, List<InstalledAddon?> Copies)> found = await Task.Run(() => addons
            .Select(a => (a, installer.Places(a).Select(p => AddonInstaller.Installed(a, p)).ToList())).ToList(), cancel).ConfigureAwait(false);
        if (!found.Exists(f => f.Copies.Exists(c => c?.Version is not null))) return [];
        // All of the catalog's, as the Add-ons page asks for them: both share the answers kept for an hour.
        IReadOnlyDictionary<string, AddonRelease> newest =
            await releases.LoadAsync([.. addons.Select(a => a.Repository)], refresh: false, cancel).ConfigureAwait(false);
        return [.. found.Select(f => Of(f.Addon, newest.GetValueOrDefault(f.Addon.Repository), f.Copies)).OfType<AddonUpdate>()];
    }

    /// <summary>The add-on's update, when one of its installed copies (a livery may be in several aircraft) is of another version; else null.</summary>
    public static AddonUpdate? Of(Addon addon, AddonRelease? newest, IEnumerable<InstalledAddon?> copies) =>
        newest is not null && copies.FirstOrDefault(c => c?.Version is { } version && version != newest.Version) is { Version: { } installed }
            ? new AddonUpdate(addon.Name, installed, newest.Version)
            : null;
}
