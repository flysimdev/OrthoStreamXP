using System.Text.Json;

namespace OrthoStreamXP.Setup;

/// <summary>
/// The catalog's add-ons the person has seen on the Add-ons page, kept by id in a file, to tell which ones were added
/// since. Without the file (the first look) all there are count as seen: only what comes later is new.
/// </summary>
internal sealed class SeenAddons(string file)
{
    /// <summary>The add-ons of the catalog not seen yet.</summary>
    public IReadOnlyList<Addon> NewIn(IReadOnlyList<Addon> catalog)
    {
        if (Read() is { } seen) return [.. catalog.Where(a => !seen.Contains(a.Id))];
        Mark(catalog);
        return [];
    }

    /// <summary>The person was shown these. Those seen before stay seen, also when the catalog no longer has them.</summary>
    public void Mark(IReadOnlyList<Addon> shown)
    {
        // An empty catalog (one in a newer format) is no first look: everything would be new after it.
        if (shown.Count == 0) return;
        HashSet<string> seen = Read() ?? [];
        int before = seen.Count;
        seen.UnionWith(shown.Select(a => a.Id));
        if (seen.Count == before) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            AtomicFile.Write(file, JsonSerializer.SerializeToUtf8Bytes(seen));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Could not keep which add-ons were seen: {ex.Message}");
        }
    }

    private HashSet<string>? Read()
    {
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(file)) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
