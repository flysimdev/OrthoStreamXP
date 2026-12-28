using System.Text.Json;

namespace OrthoStreamXP.Setup;

/// <summary>
/// Installs, updates and removes add-ons in an X-Plane folder: a plugin in Resources\plugins\&lt;folder&gt;, a livery in its
/// aircraft's liveries\&lt;folder&gt;. A livery may have several places: each copy of its aircraft (the default one, and a
/// copy another add-on made, as SimCoders' REP does) holds its own. The new version is unpacked beside the folder and put in its place in one move, so
/// X-Plane never finds half an add-on; the files a plugin's folder holds that its release does not (its settings, made by
/// the plugin) are carried over. A marker file in the folder says which version OrthoStreamXP installed.
/// </summary>
/// <param name="downloads">Where the zips are downloaded to (and resumed from after a stop); each is deleted once installed.</param>
/// <param name="running">The simulator status probe, defaulting to desktop process observation.</param>
/// <param name="moveDirectory">The directory move operation used for the staged swap and rollback.</param>
internal sealed class AddonInstaller(AssetDownload download, string xplane, string downloads,
    Func<bool?>? running = null, Action<string, string>? moveDirectory = null)
{
    public const string MarkerFile = "orthostreamxp-addon.json";
    private const string OldSuffix = ".orthostreamxp-old";
    private readonly Func<bool?> _running = running ?? SystemCheck.IsXPlaneRunning;
    private readonly Action<string, string> _moveDirectory = moveDirectory ?? Directory.Move;

    /// <summary>How deep below X-Plane's Aircraft folder an aircraft's .acf is looked for (Aircraft\Laminar Research\Cessna 172 SP\x.acf).</summary>
    private const int AcfDepth = 3;

    /// <summary>
    /// Where the add-on can go, as found now: X-Plane's plugins folder for a plugin; for a livery, the folder of each
    /// aircraft holding its .acf (or its aircraft folder alone, when the catalog names no .acf). The catalog's own aircraft
    /// folder comes first. Empty when X-Plane has no place for it.
    /// </summary>
    public IReadOnlyList<string> Places(Addon addon)
    {
        if (addon.Kind == AddonKind.Plugin)
        {
            string plugins = Path.Join(xplane, "Resources", "plugins");
            return Directory.Exists(plugins) ? [plugins] : [];
        }
        if (!PortableName.IsRelativePath(addon.Aircraft) ||
            (addon.Acf is not null && !PortableName.IsValid(addon.Acf))) return [];
        var places = new List<string>();
        string named = Path.Join(xplane, "Aircraft", PortableName.NormalizeRelative(addon.Aircraft).Replace('/', Path.DirectorySeparatorChar));
        if (Directory.Exists(named)) places.Add(named);
        string aircraft = Path.Join(xplane, "Aircraft");
        if (addon.Acf is { } acf && Directory.Exists(aircraft))
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true, MaxRecursionDepth = AcfDepth, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive,
            };
            try
            {
                foreach (string directory in Directory.EnumerateFiles(aircraft, acf, options)
                             .Select(file => Path.GetDirectoryName(file)!).Order(StringComparer.OrdinalIgnoreCase))
                    if (!places.Any(place => MountSettings.SamePath(place, directory))) places.Add(directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warning($"The aircraft for {addon.Name} could not be looked for in {aircraft}: {ex.Message}");
            }
        }
        return places;
    }

    /// <summary>The add-on's folder in a place of <see cref="Places"/> (it may not exist).</summary>
    public static string FolderOf(Addon addon, string place)
    {
        if (!PortableName.IsValid(addon.Folder))
            throw new InstallException($"The add-on folder name '{addon.Folder}' cannot be used.");
        return addon.Kind == AddonKind.Plugin ? Path.Join(place, addon.Folder) : Path.Join(place, "liveries", addon.Folder);
    }

    private static string InstallFolder(Addon addon, string place)
    {
        string folder = FolderOf(addon, place);
        try
        {
            return ZipUnpacker.PathInside(place, Path.GetRelativePath(place, folder));
        }
        catch (InvalidDataException ex)
        {
            throw new InstallException($"{addon.Name}: {ex.Message}", ex);
        }
    }

    /// <summary>The add-on's folder in the place when it exists, with the version OrthoStreamXP installed (null for one put there by hand).</summary>
    public static InstalledAddon? Installed(Addon addon, string place)
    {
        string folder = FolderOf(addon, place);
        return Directory.Exists(folder) ? new InstalledAddon(ReadVersion(folder)) : null;
    }

    /// <summary>Downloads the release's zip and puts its files in the add-on's folder in the place, in place of what was there.</summary>
    /// <exception cref="InstallException">X-Plane has the add-on's files open, or the place is missing.</exception>
    /// <exception cref="IOException">The download failed.</exception>
    /// <exception cref="InvalidDataException">The zip is not of an add-on of this kind.</exception>
    public async Task InstallAsync(Addon addon, string place, AddonRelease release, IProgress<InstallProgress> progress, CancellationToken cancel)
    {
        if (!Directory.Exists(place))
            throw new InstallException(addon.Kind == AddonKind.Plugin
                ? $"X-Plane's plugins folder was not found in {xplane}."
                : $"{addon.Name} is a livery of the {addon.Aircraft} aircraft, which was not found at {place}.");
        _ = InstallFolder(addon, place);
        if (!release.Zip.IsUsable)
            throw new InstallException($"The download for {addon.Name} has an unusable file name or address.");
        string zip = ZipUnpacker.PathInside(downloads, release.Zip.Name);
        long done = File.Exists(zip) ? Math.Min(new FileInfo(zip).Length, release.Zip.Size) : 0;
        progress.Report(new InstallProgress("Downloading", done, release.Zip.Size));
        await download.GetAsync(release.Zip, zip, bytes =>
        {
            done += bytes;
            progress.Report(new InstallProgress("Downloading", done, release.Zip.Size));
        }, cancel).ConfigureAwait(false);
        progress.Report(new InstallProgress("Installing", release.Zip.Size, release.Zip.Size));
        await Task.Run(() => Replace(addon, place, release, zip, cancel), cancel).ConfigureAwait(false);
        TryDelete(() => File.Delete(zip), zip);
        Log.Info($"{addon.Name} {release.Version} was installed in {FolderOf(addon, place)}");
    }

    /// <summary>Deletes the add-on's folder in the place.</summary>
    /// <exception cref="InstallException">X-Plane has its files open.</exception>
    public static void Remove(Addon addon, string place, Func<bool?>? running = null)
    {
        string folder = InstallFolder(addon, place);
        if (!Directory.Exists(folder)) return;
        RequireIdle(running ?? SystemCheck.IsXPlaneRunning);
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InstallException($"{addon.Name} could not be removed: {ex.Message} Close X-Plane, then try again.", ex);
        }
        Log.Info($"{addon.Name} was removed from {folder}");
    }

    private void Replace(Addon addon, string place, AddonRelease release, string zip, CancellationToken cancel)
    {
        string folder = InstallFolder(addon, place), old = folder + OldSuffix;
        ZipUnpacker.RejectLink(old);
        string parent = Path.GetDirectoryName(folder)!;
        Directory.CreateDirectory(parent);

        string staged = ZipUnpacker.CreateStagingDirectory(parent);
        try
        {
            if (Directory.Exists(old))
            {
                RequireIdle(_running);
                if (Directory.Exists(folder)) Directory.Delete(old, recursive: true);
                else _moveDirectory(old, folder);
            }

            IReadOnlyList<string> files;
            using (FileStream stream = File.OpenRead(zip))
                files = AddonArchive.Unpack(stream, staged, addon.Kind, cancel);
            if (addon.Kind == AddonKind.Plugin && Directory.Exists(folder)) CarryOver(folder, staged, files);
            File.WriteAllText(ZipUnpacker.PathInside(staged, MarkerFile), JsonSerializer.Serialize(new Marker(addon.Id, release.Version)));
            cancel.ThrowIfCancellationRequested();
            bool hadOriginal = Directory.Exists(folder);
            if (hadOriginal)
            {
                RequireIdle(_running);
                cancel.ThrowIfCancellationRequested();
                _moveDirectory(folder, old);
            }
            try
            {
                _moveDirectory(staged, folder);
            }
            catch
            {
                if (hadOriginal) _moveDirectory(old, folder);
                throw;
            }
            DeleteLeftover(old);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InstallException($"{addon.Name} could not be installed: {ex.Message} If X-Plane is running, close it, then try again.", ex);
        }
        finally
        {
            DeleteLeftover(staged);
        }
    }

    private static void RequireIdle(Func<bool?> running)
    {
        if (running() is not false)
            throw new InstallException("Close X-Plane and try again. OrthoStreamXP must confirm it is closed before changing an installed add-on.");
    }

    /// <summary>
    /// The old folder's files the release does not bring (a plugin's settings), copied into the new one. Not the old
    /// plugin itself (.xpl files, the platform folders) or the old marker: a plugin that changed its layout is not loaded twice.
    /// </summary>
    private static void CarryOver(string folder, string staged, IReadOnlyList<string> released)
    {
        var brought = new HashSet<string>(released, StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false,
        };
        foreach (string file in Directory.EnumerateFiles(folder, "*", options))
        {
            string relative = Path.GetRelativePath(folder, file);
            string top = relative.Split(Path.DirectorySeparatorChar)[0];
            bool plugin = file.EndsWith(".xpl", StringComparison.OrdinalIgnoreCase)
                          || (relative.Contains(Path.DirectorySeparatorChar, StringComparison.Ordinal) && AddonArchive.IsPlatformFolder(top));
            if (plugin || brought.Contains(relative) || relative.Equals(MarkerFile, StringComparison.OrdinalIgnoreCase)) continue;
            string target = ZipUnpacker.PathInside(staged, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private static string? ReadVersion(string folder)
    {
        string marker = Path.Join(folder, MarkerFile);
        try
        {
            return File.Exists(marker) ? JsonSerializer.Deserialize<Marker>(File.ReadAllText(marker))?.Version : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>What an earlier, interrupted install left beside the folder.</summary>
    private static void DeleteLeftover(string folder) => TryDelete(() =>
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }, folder);

    private static void TryDelete(Action delete, string path)
    {
        try
        {
            delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Could not delete {path}: {ex.Message}");
        }
    }

    private sealed record Marker(string Id, string Version);
}
