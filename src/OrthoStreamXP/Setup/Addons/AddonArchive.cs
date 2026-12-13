using System.IO.Compression;

namespace OrthoStreamXP.Setup;

/// <summary>
/// Unpacks an add-on's zip into its folder. A plugin's zip holds the plugin's folder (TrimSpeedXP/64/win.xpl) and maybe a
/// user guide beside it: the folder's files and the zip's loose top files (the guide) go into the add-on's folder. A livery's
/// zip holds the livery's one folder, or the livery's files at its top. An entry that would land outside is refused.
/// </summary>
internal static class AddonArchive
{
    /// <summary>The folders an X-Plane plugin keeps its .xpl files in, below the plugin's own folder.</summary>
    private static readonly string[] PlatformFolders = ["64", "32", "win_x64", "mac_x64", "lin_x64", "win", "mac", "lin"];

    /// <summary>A folder a plugin keeps its .xpl files in (64, win_x64...).</summary>
    internal static bool IsPlatformFolder(string name) => PlatformFolders.Contains(name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Unpacks the add-on's files into <paramref name="destination"/>; returns them, relative.</summary>
    /// <exception cref="InvalidDataException">A plugin's zip holds no .xpl, or an entry points outside the folder.</exception>
    public static IReadOnlyList<string> Unpack(Stream zip, string destination, AddonKind kind, CancellationToken cancel)
    {
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        string prefix = ContentPrefix([.. archive.Entries.Select(e => e.FullName.Replace('\\', '/'))], kind);
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination)) + Path.DirectorySeparatorChar;
        var written = new List<string>();
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            cancel.ThrowIfCancellationRequested();
            string name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith('/')) continue;
            string? relative = name.StartsWith(prefix, StringComparison.Ordinal) ? name[prefix.Length..]
                : !name.Contains('/', StringComparison.Ordinal) ? name // a loose top file: the user guide
                : null;
            if (relative is null) continue;
            string path = ZipUnpacker.PathInside(root, relative, entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path, overwrite: true);
            written.Add(relative.Replace('/', Path.DirectorySeparatorChar));
        }
        return written;
    }

    /// <summary>
    /// The path in the zip of the add-on's own folder ("TrimSpeedXP/", "" at the top). A plugin's is the folder of its first
    /// .xpl, or the folder above when that is a platform folder (64, win_x64...); a livery's is the zip's one top folder,
    /// or the top when there are several.
    /// </summary>
    /// <exception cref="InvalidDataException">A plugin's zip holds no .xpl.</exception>
    internal static string ContentPrefix(IReadOnlyList<string> entries, AddonKind kind)
    {
        if (kind == AddonKind.Plugin)
        {
            string xpl = entries.FirstOrDefault(e => e.EndsWith(".xpl", StringComparison.OrdinalIgnoreCase))
                         ?? throw new InvalidDataException("The zip holds no X-Plane plugin (no .xpl file)");
            string[] folders = xpl.Split('/')[..^1];
            if (folders.Length > 0 && IsPlatformFolder(folders[^1])) folders = folders[..^1];
            return folders.Length == 0 ? "" : string.Join('/', folders) + "/";
        }
        string[] tops = [.. entries.Where(e => e.Contains('/', StringComparison.Ordinal)).Select(e => e[..(e.IndexOf('/', StringComparison.Ordinal) + 1)]).Distinct(StringComparer.Ordinal)];
        return tops.Length == 1 ? tops[0] : "";
    }
}
