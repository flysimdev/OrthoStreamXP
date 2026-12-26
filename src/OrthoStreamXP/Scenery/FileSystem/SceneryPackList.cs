using System.Text;

namespace OrthoStreamXP.Scenery;

/// <summary>
/// The entries of X-Plane's Custom Scenery\scenery_packs.ini, for the person to switch on or off and reorder. The file is read
/// again for every change, so what changed it meanwhile (X-Plane, a mount starting or stopping) is kept; the other lines and the
/// line endings stay.
/// </summary>
internal sealed class SceneryPackList(string customScenery)
{
    public string FilePath { get; } = Path.Join(customScenery, SceneryPacks.FileName);

    /// <summary>The entries in the file's order (highest priority first); none while there is no file.</summary>
    public IReadOnlyList<SceneryPackEntry> Read() =>
        File.Exists(FilePath) ? [.. File.ReadAllLines(FilePath).Select(SceneryPackEntry.Parse).OfType<SceneryPackEntry>()] : [];

    /// <summary>
    /// Switches the entries at <paramref name="path"/> on or off in place. Returns whether the file changed (not when there is
    /// no such entry, or it already is that way).
    /// </summary>
    public bool SetEnabled(string path, bool enabled) => Change(lines =>
    {
        bool changed = false;
        for (int i = 0; i < lines.Count; i++)
        {
            if (SceneryPackEntry.Parse(lines[i]) is not { } entry || entry.Enabled == enabled || !entry.IsAt(path)) continue;
            lines[i] = (entry with { Enabled = enabled }).ToLine();
            changed = true;
        }
        return changed;
    });

    /// <summary>
    /// Moves the entry at <paramref name="path"/> so it becomes entry number <paramref name="to"/> (0 is the first, the highest
    /// priority in X-Plane); the entries between shift by one, and the lines that are not entries keep their places. Returns
    /// whether the file changed (not when there is no such entry, it already is there, or <paramref name="to"/> is outside the list).
    /// </summary>
    public bool MoveTo(string path, int to) => Change(lines =>
    {
        int[] entries = [.. Enumerable.Range(0, lines.Count).Where(i => SceneryPackEntry.Parse(lines[i]) is not null)];
        int from = Array.FindIndex(entries, i => SceneryPackEntry.Parse(lines[i])!.IsAt(path));
        if (from < 0 || to < 0 || to >= entries.Length || from == to) return false;
        string moved = lines[entries[from]];
        int step = to < from ? -1 : 1;
        for (int k = from; k != to; k += step) lines[entries[k]] = lines[entries[k + step]];
        lines[entries[to]] = moved;
        return true;
    });

    /// <summary>
    /// Adds an enabled entry for <paramref name="path"/> just before the entry at <paramref name="above"/>, so X-Plane gives it
    /// priority over that one and no other; before the first entry when <paramref name="above"/> is not listed (after the file's
    /// other lines when it has no entry yet). Returns whether the file changed (not when it already lists the path, or there is no
    /// file: X-Plane lists a new package first itself when it writes the file).
    /// </summary>
    public bool AddAbove(string path, string above) => Change(lines =>
    {
        if (lines.Exists(line => SceneryPackEntry.Parse(line)?.IsAt(path) == true)) return false;
        int at = lines.FindIndex(line => SceneryPackEntry.Parse(line)?.IsAt(above) == true);
        if (at < 0) at = lines.FindIndex(line => SceneryPackEntry.Parse(line) is not null);
        lines.Insert(at < 0 ? lines.Count : at, new SceneryPackEntry(path, Enabled: true).ToLine());
        return true;
    });

    /// <summary>
    /// Adds an enabled entry for <paramref name="path"/> just after the entry at <paramref name="below"/>, so that one keeps priority
    /// over it; before the first entry when <paramref name="below"/> is not listed. Returns whether the file changed, as
    /// <see cref="AddAbove"/> does.
    /// </summary>
    public bool AddBelow(string path, string below) => Change(lines =>
    {
        if (lines.Exists(line => SceneryPackEntry.Parse(line)?.IsAt(path) == true)) return false;
        int at = lines.FindIndex(line => SceneryPackEntry.Parse(line)?.IsAt(below) == true);
        if (at >= 0) at++;
        else at = lines.FindIndex(line => SceneryPackEntry.Parse(line) is not null);
        lines.Insert(at < 0 ? lines.Count : at, new SceneryPackEntry(path, Enabled: true).ToLine());
        return true;
    });

    /// <summary>
    /// Moves the entries that <paramref name="which"/> picks and that are below the entry at <paramref name="path"/> to just before
    /// it, in their order and switched on or off as they were. Returns the names of those moved.
    /// </summary>
    public IReadOnlyList<string> RaiseAbove(string path, Func<SceneryPackEntry, bool> which)
    {
        var raised = new List<string>();
        Change(lines =>
        {
            int at = lines.FindIndex(line => SceneryPackEntry.Parse(line)?.IsAt(path) == true);
            if (at < 0) return false;
            for (int i = at + 1; i < lines.Count; i++)
            {
                if (SceneryPackEntry.Parse(lines[i]) is not { } entry || !which(entry)) continue;
                string line = lines[i];
                lines.RemoveAt(i);
                lines.Insert(at++, line);
                raised.Add(entry.Name);
            }
            return raised.Count > 0;
        });
        return raised;
    }

    /// <summary>Reads the file's lines, lets <paramref name="edit"/> change them in place, and writes them back if it did.</summary>
    private bool Change(Func<List<string>, bool> edit)
    {
        if (!File.Exists(FilePath)) return false;
        string text = File.ReadAllText(FilePath);
        string newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        List<string> lines = [.. text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n')];
        if (!edit(lines)) return false;
        AtomicFile.Write(FilePath, Encoding.UTF8.GetBytes(string.Join(newline, lines) + newline));
        return true;
    }
}
