using System.Runtime.Versioning;

namespace OrthoStreamXP;

[SupportedOSPlatform("windows")]
internal sealed class WindowsStorage : IStorage
{
    private readonly PathIdentity _identity = new(StringComparison.OrdinalIgnoreCase);

    public WindowsStorage() : this(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)) { }

    internal WindowsStorage(string localAppData)
    {
        string root = Path.Join(localAppData, "OrthoStreamXP");
        Paths = new(root, Path.Join(root, "logs"));
    }

    public DataPaths Paths { get; }

    public long? FreeBytes(string? folder)
    {
        try
        {
            return string.IsNullOrWhiteSpace(folder) || Path.GetPathRoot(Path.GetFullPath(folder)) is not { Length: > 0 } root
                ? null
                : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public bool SamePath(string a, string b) => _identity.SamePath(a, b);
    public bool IsWithinOrEqual(string folder, string parent) => _identity.IsWithinOrEqual(folder, parent);
}
