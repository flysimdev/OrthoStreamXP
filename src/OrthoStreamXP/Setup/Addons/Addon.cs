namespace OrthoStreamXP.Setup;

/// <summary>What an add-on is, which says where in X-Plane it goes.</summary>
internal enum AddonKind
{
    /// <summary>Goes into X-Plane 12\Resources\plugins\&lt;folder&gt;.</summary>
    Plugin,

    /// <summary>Goes into X-Plane 12\Aircraft\&lt;aircraft&gt;\liveries\&lt;folder&gt;.</summary>
    Livery,
}

/// <summary>
/// A plugin or livery of the add-ons catalog (<see cref="AddonCatalog"/>). Its versions are the releases of its own GitHub
/// repository: the newest one's zip is what is installed.
/// </summary>
/// <param name="Id">The catalog's own name for it (lower case letters, digits, '-', '_' and '.').</param>
/// <param name="Repository">owner/name on GitHub.</param>
/// <param name="Folder">The folder it is installed as: a plain folder name.</param>
/// <param name="Aircraft">A livery's aircraft folder, under X-Plane's Aircraft folder (Laminar Research/Cessna 172 SP); null for a plugin.</param>
/// <param name="Picture">A picture for its card, or null.</param>
/// <param name="Acf">
/// A livery's aircraft file (Cessna_172SP.acf): every aircraft folder holding it is offered, so a copy of the aircraft (as
/// SimCoders' REP makes) can have the livery too. Null: the livery goes into <paramref name="Aircraft"/> only.
/// </param>
internal sealed record Addon(string Id, AddonKind Kind, string Name, string Summary, string Repository, string Folder, string? Aircraft, Uri? Picture,
    string? Acf = null)
{
    public string ProjectPage => "https://github.com/" + Repository;
}

/// <summary>An add-on's newest release: its version (the release's tag), its zip and its notes (Markdown; empty for none, null when not known).</summary>
internal sealed record AddonRelease(string Version, MeshAsset Zip, string? Notes = null);

/// <summary>An add-on's folder in X-Plane; <paramref name="Version"/> is null when it was not installed by OrthoStreamXP.</summary>
internal sealed record InstalledAddon(string? Version);
