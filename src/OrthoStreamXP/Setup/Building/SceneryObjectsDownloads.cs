using OrthoLifeXP.Overture;

namespace OrthoStreamXP.Setup;

/// <summary>A kind of file the world objects download.</summary>
internal enum DownloadKind
{
    /// <summary>OpenStreetMap by region, from Geofabrik, and its list of regions.</summary>
    Maps,
    /// <summary>Meta's tree heights, a folder for each level.</summary>
    TreeHeights,
    /// <summary>The buildings OpenStreetMap lacks, from Overture Maps, a file for each tile.</summary>
    MissingBuildings,
}

/// <summary>What files take on the disk.</summary>
internal readonly record struct DiskUse(int Files, long Bytes);

/// <summary>
/// The files the SceneryObjects engine downloaded into <paramref name="folder"/>, to measure and to delete. Only files named as the
/// engine names them are touched: the water read from the maps (<c>water</c>) stays, as does anything else someone put there.
/// </summary>
internal sealed class SceneryObjectsDownloads(string folder)
{
    public DiskUse Measure(DownloadKind kind)
    {
        int files = 0;
        long bytes = 0;
        foreach (FileInfo file in FilesOf(kind))
        {
            files++;
            bytes += file.Length;
        }
        return new DiskUse(files, bytes);
    }

    /// <summary>Deletes them; returns what was deleted and, if some could not be, why the first could not.</summary>
    public (DiskUse Deleted, string? Problem) Delete(DownloadKind kind)
    {
        int files = 0;
        long bytes = 0;
        string? problem = null;
        foreach (FileInfo file in FilesOf(kind))
        {
            try
            {
                long length = file.Length;
                file.Delete();
                files++;
                bytes += length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problem ??= ex.Message;
            }
        }
        return (new DiskUse(files, bytes), problem);
    }

    /// <summary>With what a download that was broken off by force may have left (<c>.part</c>).</summary>
    private List<FileInfo> FilesOf(DownloadKind kind)
    {
        var root = new DirectoryInfo(folder);
        if (!root.Exists) return [];
        return kind switch
        {
            DownloadKind.Maps => [.. root.EnumerateFiles().Where(f => IsNamed(f, ".osm.pbf") || IsNamed(f, "index-v1.json"))],
            DownloadKind.TreeHeights => [.. root.EnumerateDirectories().Where(d => d.Name is "canopy" or "canopy-0" or "canopy-1" or "canopy-2" or "canopy-3")
                .SelectMany(d => d.EnumerateFiles()).Where(f => IsNamed(f, ".canopy"))],
            _ => [.. root.EnumerateDirectories(FootprintStore.FolderName).SelectMany(d => d.EnumerateFiles()).Where(f => IsNamed(f, FootprintStore.Ending))],
        };
    }

    private static bool IsNamed(FileInfo file, string end) =>
        file.Name.EndsWith(end, StringComparison.OrdinalIgnoreCase) || file.Name.EndsWith(end + ".part", StringComparison.OrdinalIgnoreCase);
}
