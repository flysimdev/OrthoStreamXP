using System.Collections;

namespace OrthoStreamXP.Scenery;

/// <summary>Stable directory names with metadata computed only as the caller consumes entries.</summary>
internal sealed class SceneryDirectorySnapshot(IReadOnlyList<FileSystemInfo> items, Func<FileSystemInfo, SceneryFileMetadata> describe)
    : IReadOnlyList<SceneryDirectoryEntry>
{
    private readonly Lock _gate = new();
    private readonly SceneryFileMetadata?[] _metadata = new SceneryFileMetadata?[items.Count];

    public int Count => items.Count;
    public string NameAt(int index) => items[index].Name;

    public SceneryDirectoryEntry this[int index]
    {
        get
        {
            lock (_gate) return new(NameAt(index), _metadata[index] ??= describe(items[index]));
        }
    }

    public IEnumerator<SceneryDirectoryEntry> GetEnumerator()
    {
        for (int i = 0; i < Count; i++) yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
