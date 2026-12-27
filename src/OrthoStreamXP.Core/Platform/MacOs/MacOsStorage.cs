using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OrthoStreamXP;

[SupportedOSPlatform("macos")]
internal sealed class MacOsStorage : IStorage
{
    private readonly PathIdentity _identity = new(ResolveIdentity);

    public MacOsStorage() : this(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) { }

    internal MacOsStorage(string home) => Paths = PathsIn(home);

    private static DataPaths PathsIn(string home)
    {
        if (string.IsNullOrWhiteSpace(home) || !Path.IsPathFullyQualified(home))
            throw new IOException("The home directory could not be determined.");
        return new(Path.Join(home, "Library", "Application Support", "OrthoStreamXP"),
                   Path.Join(home, "Library", "Logs", "OrthoStreamXP"));
    }

    public DataPaths Paths { get; }

    public long? FreeBytes(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return null;
        try
        {
            (string existing, _) = ResolveAncestor(PathIdentity.FullPath(folder));
            long? native = DarwinNative.StatVfs(existing, out StatVfs stat) == 0 ? stat.AvailableBytes() : null;
            try
            {
                return new DriveInfo(existing).AvailableFreeSpace;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                return native;
            }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public bool SamePath(string a, string b) => _identity.SamePath(a, b);
    public bool IsWithinOrEqual(string folder, string parent) => _identity.IsWithinOrEqual(folder, parent);

    private static PathIdentity.ResolvedPath ResolveIdentity(string full)
    {
        (string existing, string suffix) = ResolveAncestor(full);
        if (DarwinNative.LStat(existing, out DarwinStat stat) != 0)
            throw PathError(existing, Marshal.GetLastPInvokeError());
        return new(Path.Join(existing, suffix), CasePolicy(existing),
            suffix.Length == 0 ? new(stat.Device, stat.Inode) : null);
    }

    internal static (string Existing, string Suffix) ResolveAncestor(string full)
    {
        string path = full;
        string suffix = "";
        while (true)
        {
            nint result = DarwinNative.RealPath(path, 0);
            if (result != 0)
            {
                try
                {
                    string existing = Marshal.PtrToStringUTF8(result)!;
                    if (suffix.Length > 0 && existing is "/Volumes" or "/")
                    {
                        if (full.StartsWith("/Volumes/", StringComparison.OrdinalIgnoreCase) || existing == "/Volumes")
                            throw new IOException($"The volume for '{full}' is unavailable.");
                    }
                    return (existing, suffix);
                }
                finally
                {
                    DarwinNative.Free(result);
                }
            }

            int error = Marshal.GetLastPInvokeError();
            if (error != DarwinNative.Missing || DarwinNative.LStat(path, out _) == 0)
                throw PathError(path, error);
            error = Marshal.GetLastPInvokeError();
            if (error != DarwinNative.Missing || Path.GetDirectoryName(path) is not { } parent)
                throw PathError(path, error);
            suffix = Path.Join(Path.GetFileName(path), suffix);
            path = parent;
        }
    }

    internal static StringComparison? CasePolicy(string existing)
    {
        const uint caseSensitive = 0x100;
        string? root = DriveInfo.GetDrives().Select(drive => PathIdentity.FullPath(drive.Name))
            .Where(path => PathIdentity.IsWithinOrEqual(existing, path, StringComparison.Ordinal))
            .MaxBy(path => path.Length);
        if (root is null) return null;
        var request = new AttrList { BitmapCount = 5, Volume = 0x80000000 | 0x00020000 };
        if (DarwinNative.GetAttrList(root, ref request, out VolumeReply reply, 36, 0) != 0
            || reply.Length != 36 || (reply.ValidFormat & caseSensitive) == 0)
            return null;
        return (reply.Format & caseSensitive) == 0 ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    }

    private static IOException PathError(string path, int error) =>
        new($"Cannot resolve the path '{path}' (errno {error}).");
}
