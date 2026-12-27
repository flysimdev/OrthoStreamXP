using System.IO.Compression;

namespace OrthoStreamXP.Setup;

/// <summary>
/// Unpacks a region's zip into a folder. The zips hold their package under a folder of their own (z_eur_03/Earth nav data/...,
/// and the overlays one or two folders deeper), which is taken off: the files land where the package keeps them. Each file
/// is written beside its place and renamed over it, so an interrupted unpack leaves no half file; an entry that would land
/// outside the folder is refused.
/// </summary>
internal static class ZipUnpacker
{
    private const string EarthNavData = "Earth nav data/";

    /// <summary>Unpacks the files under the zip's package folder (the folder that holds Earth nav data); returns them, relative.</summary>
    /// <exception cref="InvalidDataException">The zip holds no package, or an entry points outside the folder.</exception>
    public static IReadOnlyList<string> Unpack(Stream zip, string destination, CancellationToken cancel)
    {
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        string[] names = EntryNames(archive, cancel);
        string prefix = PackagePrefix(names)
                        ?? throw new InvalidDataException("The zip holds no scenery package (no Earth nav data folder)");
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        RejectLink(root);
        string staging = CreateStagingDirectory(Path.GetDirectoryName(root) ?? root);
        try
        {
            string temporary = Path.Join(staging, "entry");
            var written = new List<string>();
            for (int i = 0; i < names.Length; i++)
            {
                cancel.ThrowIfCancellationRequested();
                string name = names[i];
                if (!name.StartsWith(prefix, StringComparison.Ordinal) || name.EndsWith('/')) continue;
                string relative = name[prefix.Length..];
                string path = PathInside(root, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                archive.Entries[i].ExtractToFile(temporary);
                File.Move(temporary, path, overwrite: true);
                written.Add(relative);
            }
            return written;
        }
        finally
        {
            Directory.Delete(staging, recursive: true);
        }
    }

    /// <summary>Checks every entry before an archive's directory prefix is selected or removed.</summary>
    internal static string[] EntryNames(ZipArchive archive, CancellationToken cancel)
    {
        var names = new string[archive.Entries.Count];
        for (int i = 0; i < names.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            ZipArchiveEntry entry = archive.Entries[i];
            const int UnixFileType = 0xF000, UnixSymlink = 0xA000;
            if (((entry.ExternalAttributes >> 16) & UnixFileType) == UnixSymlink ||
                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"The zip entry {entry.FullName} is a symbolic link");

            string name = entry.FullName.Replace('\\', '/');
            bool directory = name.EndsWith('/');
            string path = PortableName.NormalizeRelative(directory ? name[..^1] : name);
            names[i] = directory ? path + "/" : path;
        }
        return names;
    }

    /// <summary>Validates relative package paths and refuses links from the extraction root through the destination.</summary>
    internal static string PathInside(string root, string relative)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string portable = PortableName.NormalizeRelative(relative);
        string native = portable.Replace('/', Path.DirectorySeparatorChar);
        string path = Path.GetFullPath(Path.Join(root, native));
        string prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        if (!path.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidDataException($"The package path {relative} points outside the package");

        RejectLink(root);
        string componentPath = root;
        foreach (string component in portable.Split('/'))
        {
            componentPath = Path.Join(componentPath, component);
            RejectLink(componentPath);
        }
        return path;
    }

    internal static void RejectLink(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"The package path {path} is a symbolic link");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // A new file or directory has no attributes yet.
        }
    }

    internal static string CreateStagingDirectory(string parent)
    {
        string path = Path.Join(parent, $".orthostreamxp-stage-{Guid.NewGuid():N}");
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    /// <summary>The path in the zip of the folder holding Earth nav data ("z_eur_03/", "" at the top), or null when there is none.</summary>
    internal static string? PackagePrefix(IEnumerable<string> entries)
    {
        foreach (string name in entries)
        {
            if (name.StartsWith(EarthNavData, StringComparison.Ordinal)) return "";
            int at = name.IndexOf("/" + EarthNavData, StringComparison.Ordinal);
            if (at >= 0) return name[..(at + 1)];
        }
        return null;
    }
}

/// <summary>Files read one after another as one seekable stream: the parts of a zip cut in pieces (y_eur_overlays.zip.00, .01...).</summary>
internal sealed class ConcatenatedStream : Stream
{
    private readonly FileStream[] _parts;
    private readonly long[] _starts;
    private long _position;

    public ConcatenatedStream(IReadOnlyList<string> files)
    {
        _parts = new FileStream[files.Count];
        _starts = new long[files.Count + 1];
        try
        {
            for (int i = 0; i < files.Count; i++)
            {
                _parts[i] = new FileStream(files[i], FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
                _starts[i + 1] = _starts[i] + _parts[i].Length;
            }
        }
        catch
        {
            Dispose(true);
            throw;
        }
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _starts[^1];

    public override long Position
    {
        get => _position;
        set => _position = Math.Clamp(value, 0, Length);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (_position >= Length || buffer.IsEmpty) return 0;
        int part = Array.BinarySearch(_starts, _position);
        part = part >= 0 ? part : ~part - 1;
        while (part < _parts.Length - 1 && _starts[part + 1] <= _position) part++;
        FileStream file = _parts[part];
        file.Position = _position - _starts[part];
        int read = file.Read(buffer[..(int)Math.Min(buffer.Length, _starts[part + 1] - _position)]);
        _position += read;
        return read;
    }

    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => _position + offset,
        _ => Length + offset,
    };

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            foreach (FileStream? part in _parts)
                part?.Dispose();
        base.Dispose(disposing);
    }
}
