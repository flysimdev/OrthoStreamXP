using System.Text.Json;

namespace OrthoStreamXP.Setup;

/// <summary>
/// The one overlays package every downloaded region shares (<see cref="MeshRegion.OverlaysPackageName"/>). It records which
/// region placed each file, so a region can be taken out again without touching the others'. A file another region placed
/// already (a square on the border of two) stays that region's.
/// </summary>
internal sealed class OverlayPackage(string packagesFolder)
{
    public const string RecordName = ".orthostreamxp-overlays.json";

    public string Folder { get; } = Path.Join(packagesFolder, MeshRegion.OverlaysPackageName);

    private string RecordFile => ZipUnpacker.PathInside(Folder, RecordName);

    /// <summary>The regions whose overlays are in the package.</summary>
    public IReadOnlyCollection<string> Regions => Load().Keys;

    /// <summary>Moves a region's unpacked overlays from <paramref name="staging"/> into the package.</summary>
    public void Add(string regionId, string staging, IReadOnlyList<string> files)
    {
        Dictionary<string, List<string>> record = Load();
        var owner = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (region, owned) in record)
            foreach (string file in owned)
                owner[file] = region;
        var placed = new List<string>();
        foreach (var (file, source, target) in MergePaths(staging, files))
        {
            if (owner.TryGetValue(file, out string? other) ? other != regionId : File.Exists(target)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(source, target, overwrite: true);
            placed.Add(file);
        }
        record[regionId] = placed;
        Save(record);
    }

    /// <summary>
    /// Moves more files of a region (the tiles AutoOrtho lacks) from <paramref name="staging"/> into the package, beside
    /// those it placed already. A file any region placed is kept, unless it is this region's and one of
    /// <paramref name="replaceable"/> (placed by an earlier version of the same tiles). A file no region placed is taken
    /// over: one left by an earlier try that stopped before its record was saved.
    /// </summary>
    /// <returns>The files placed (added or replaced).</returns>
    public IReadOnlyList<string> Append(string regionId, string staging, IReadOnlyList<string> files, IReadOnlySet<string> replaceable)
    {
        Dictionary<string, List<string>> record = Load();
        var owner = new Dictionary<string, (string Region, string File)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (region, owned) in record)
            foreach (string file in owned)
                owner[file] = (region, file);
        var replace = replaceable.Select(PortableName.NormalizeRelative).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var placed = new List<string>();
        foreach (var (file, source, target) in MergePaths(staging, files))
        {
            string destination = target;
            if (owner.TryGetValue(file, out var existing))
            {
                if (existing.Region != regionId || !replace.Contains(file)) continue;
                destination = ZipUnpacker.PathInside(Folder, existing.File);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Move(source, destination, overwrite: true);
            placed.Add(file);
        }
        List<string> added = [.. placed.Where(f => !owner.ContainsKey(f))];
        if (added.Count == 0) return placed;
        record[regionId] = [.. record.GetValueOrDefault(regionId) ?? [], .. added];
        Save(record);
        return placed;
    }

    /// <summary>Deletes the files a region placed; the package goes with its last region.</summary>
    public void Remove(string regionId)
    {
        Dictionary<string, List<string>> record = Load();
        if (!record.Remove(regionId, out List<string>? owned)) return;
        string[] paths = [.. owned.Select(file => ZipUnpacker.PathInside(Folder, file))];
        foreach (string path in paths)
            if (File.Exists(path)) File.Delete(path);
        if (record.Count == 0)
        {
            Directory.Delete(Folder, recursive: true);
            return;
        }
        RemoveEmptyFolders(Folder);
        Save(record);
    }

    private Dictionary<string, List<string>> Load()
    {
        try
        {
            string file = RecordFile;
            var record = File.Exists(file)
                ? JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(file)) ?? []
                : [];
            foreach (string region in record.Keys.ToArray())
            {
                if (record[region] is not { } files) throw new InvalidDataException($"Missing overlays for {region}");
                record[region] = [.. files.Select(PortableName.NormalizeRelative).Distinct(StringComparer.OrdinalIgnoreCase)];
            }
            return record;
        }
        catch (JsonException ex)
        {
            throw new IOException($"The record of {MeshRegion.OverlaysPackageName} could not be read: {ex.Message}", ex);
        }
    }

    private (string File, string Source, string Target)[] MergePaths(string staging, IReadOnlyList<string> files) =>
        [.. files.Select(PortableName.NormalizeRelative).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(file => (file, ZipUnpacker.PathInside(staging, file), ZipUnpacker.PathInside(Folder, file)))];

    private void Save(Dictionary<string, List<string>> record)
    {
        Directory.CreateDirectory(Folder);
        AtomicFile.Write(RecordFile, JsonSerializer.SerializeToUtf8Bytes(record));
    }

    private static void RemoveEmptyFolders(string folder)
    {
        foreach (string sub in Directory.EnumerateDirectories(folder))
        {
            if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue;
            RemoveEmptyFolders(sub);
            if (!Directory.EnumerateFileSystemEntries(sub).Any()) Directory.Delete(sub);
        }
    }
}
