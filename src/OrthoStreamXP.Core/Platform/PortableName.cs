namespace OrthoStreamXP;

/// <summary>File names shared by Windows and Unix packages and manifests.</summary>
internal static class PortableName
{
    private const string Punctuation = "<>:\"/\\|?*";
    private static readonly HashSet<string> Devices = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    public static bool IsValid(string? name) =>
        !string.IsNullOrEmpty(name) && name[^1] is not (' ' or '.') && !name.Any(IsForbidden) && !IsDevice(name);

    public static bool IsRelativePath(string? path) =>
        path is not null && path.Split('/', '\\').All(IsValid);

    public static string NormalizeRelative(string? path) =>
        IsRelativePath(path) ? path!.Replace('\\', '/') : throw new InvalidDataException($"Invalid package path: {path}");

    public static string Sanitize(string name)
    {
        string safe = string.Concat(name.Select(c => IsForbidden(c) ? '_' : c)).TrimEnd(' ', '.');
        return safe.Length == 0 || IsDevice(safe) ? "_" + safe : safe;
    }

    private static bool IsForbidden(char c) => char.IsControl(c) || Punctuation.Contains(c);

    private static bool IsDevice(string name)
    {
        int dot = name.IndexOf('.', StringComparison.Ordinal);
        return Devices.Contains((dot < 0 ? name : name[..dot]).TrimEnd(' '));
    }
}
