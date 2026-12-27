namespace OrthoStreamXP.Scenery;

/// <summary>Case-insensitive lookup on a case-sensitive source, with a bounded cache of directory names.</summary>
internal sealed class ScenerySourceIndex
{
    private const int MaxDirectories = 64;
    private const int MaxNames = 32_768;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, DirectoryNames> _directories = new(StringComparer.Ordinal);
    private int _nameCount;

    private sealed record DirectoryNames(DateTime Modified, Dictionary<string, string?> Names);

    public string? Find(string path)
    {
        string? parent = Path.GetDirectoryName(path);
        if (parent is null) return null;
        if (!Directory.Exists(parent))
        {
            parent = Find(parent);
            if (parent is null || !Directory.Exists(parent)) return null;
        }

        string name = Path.GetFileName(path);
        string exact = Path.Join(parent, name);
        if (File.Exists(exact) || Directory.Exists(exact)) return exact;
        lock (_gate)
        {
            if (!NamesIn(parent).TryGetValue(name, out string? match)) return null;
            if (match is null) throw new NtStatusException(NtStatus.ObjectNameNotFound);
            return Path.Join(parent, match);
        }
    }

    private Dictionary<string, string?> NamesIn(string folder)
    {
        DateTime modified = Directory.GetLastWriteTimeUtc(folder);
        if (_directories.TryGetValue(folder, out DirectoryNames? indexed))
        {
            if (indexed.Modified == modified) return indexed.Names;
            _directories.Remove(folder);
            _nameCount -= indexed.Names.Count;
        }

        var names = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in Directory.EnumerateFileSystemEntries(folder))
        {
            string name = Path.GetFileName(path);
            if (!names.TryAdd(name, name)) names[name] = null;
        }

        if (_directories.Count == MaxDirectories || _nameCount + names.Count > MaxNames)
        {
            _directories.Clear();
            _nameCount = 0;
        }
        if (names.Count <= MaxNames)
        {
            _directories.Add(folder, new DirectoryNames(modified, names));
            _nameCount += names.Count;
        }
        return names;
    }
}
