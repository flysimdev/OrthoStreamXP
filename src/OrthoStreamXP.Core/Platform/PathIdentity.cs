using System.Text;

namespace OrthoStreamXP;

/// <summary>Disk paths, including the identity of existing objects and the case policy for missing components.</summary>
internal sealed class PathIdentity(Func<string, PathIdentity.ResolvedPath> resolve, bool normalizeUnicode = true)
{
    internal readonly record struct FileId(int Device, ulong Inode);
    internal readonly record struct ResolvedPath(string Path, StringComparison? Comparison, FileId? Id = null);

    public PathIdentity(StringComparison comparison) : this(path => new(path, comparison), normalizeUnicode: false) { }

    public bool SamePath(string a, string b)
    {
        var first = resolve(FullPath(a));
        var second = resolve(FullPath(b));
        if (first.Id is { } id && second.Id is { } other) return id == other;
        return Matches(first, second, within: false);
    }

    public bool IsWithinOrEqual(string folder, string parent)
    {
        var child = resolve(FullPath(folder));
        var ancestor = resolve(FullPath(parent));
        if (child.Id is { } id && ancestor.Id == id) return true;
        return Matches(child, ancestor, within: true);
    }

    public static string FullPath(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    public static bool IsWithinOrEqual(string folder, string parent, StringComparison comparison) =>
        folder.Equals(parent, comparison) || (folder.Length > parent.Length && folder.StartsWith(parent, comparison)
            && (Path.EndsInDirectorySeparator(parent) || folder[parent.Length] == Path.DirectorySeparatorChar));

    private bool Matches(ResolvedPath first, ResolvedPath second, bool within)
    {
        bool Match(string a, string b, StringComparison comparison) =>
            within ? IsWithinOrEqual(a, b, comparison) : a.Equals(b, comparison);

        if (Match(first.Path, second.Path, StringComparison.Ordinal)) return true;
        if (first.Comparison == StringComparison.Ordinal || second.Comparison == StringComparison.Ordinal) return false;
        string a = normalizeUnicode ? first.Path.Normalize(NormalizationForm.FormD) : first.Path;
        string b = normalizeUnicode ? second.Path.Normalize(NormalizationForm.FormD) : second.Path;
        if (!Match(a, b, StringComparison.OrdinalIgnoreCase)) return false;
        if (first.Comparison is null || second.Comparison is null)
            throw new IOException($"Cannot determine whether these paths overlap: {first.Path} and {second.Path}");
        return true;
    }
}
