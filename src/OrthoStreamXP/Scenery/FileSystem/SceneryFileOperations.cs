using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;
using OrthoStreamXP.Setup;
using OrthoStreamXP.Textures;

namespace OrthoStreamXP.Scenery;

internal readonly record struct SceneryFileMetadata(bool IsDirectory, long Length,
    DateTime CreatedUtc, DateTime AccessedUtc, DateTime WrittenUtc);

internal readonly record struct SceneryDirectoryEntry(string Name, SceneryFileMetadata Metadata);

/// <summary>The shared read-only file operations for a mounted scenery package.</summary>
internal sealed class SceneryFileOperations(SceneryOverlay overlay, ReadLog? readLog,
    string package, SeasonClock? seasons, AreaUsage? usage, SceneryLoads? loads, ushort[]? colours)
{
    private readonly DateTime _mountedAt = DateTime.UtcNow;

    public bool Streaming => overlay.Streamer is not null;

    public SceneryHandle Open(VirtualPath path)
    {
        OverlayEntry entry = overlay.Open(path);
        if (entry.Streamed is { } streamed)
        {
            usage?.Note(AreaName.Of(streamed.Name));
            var handle = new SceneryHandle(this, path, "", false)
            {
                Streamed = streamed, Cursor = new ReadCursor(), Length = streamed.Layout.Length,
                SeasonName = streamed.Name, SeasonBlockBytes = Recolours ? 8 : 0,
            };
            TextureStreamer.Opened(streamed);
            try
            {
                readLog?.Open(package, path, "streamed");
                return handle;
            }
            catch
            {
                Close(handle);
                throw;
            }
        }
        if (entry.Content is { } content)
        {
            readLog?.Open(package, path, "memory");
            return new SceneryHandle(this, path, "", false)
            {
                Content = content, Length = content.Length, OpenedMetadata = VirtualMetadata(content.Length),
            };
        }
        if (entry.Night is { } night)
        {
            readLog?.Open(package, path, "night");
            return new SceneryHandle(this, path, "", false)
            {
                Night = night, Cursor = new ReadCursor(), Length = night.Layout.Length,
                OpenedMetadata = VirtualMetadata(night.Layout.Length),
            };
        }
        string backing = entry.Backing!;
        if (Directory.Exists(backing))
            return new SceneryHandle(this, path, backing, true) { OpenedMetadata = Describe(new DirectoryInfo(backing)) };

        // A finished build can replace the path while X-Plane still reads the original file.
        SafeFileHandle file = File.OpenHandle(backing, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            long length = RandomAccess.GetLength(file);
            var metadata = new SceneryFileMetadata(false, length,
                File.GetCreationTimeUtc(file), File.GetLastAccessTimeUtc(file), File.GetLastWriteTimeUtc(file));
            StreamedTexture? photo = overlay.Streamer?.Get(path) is { } t && t.Layout.Length == length ? t : null;
            var (seasonName, blockBytes) = SeasonTexture(path, file);
            if (usage is not null && path.IsDds && TextureName.TryParseFile(path.Name, out TextureName used))
                usage.Note(AreaName.Of(used));
            readLog?.Open(package, path, "file");
            loads?.Opened(path, package);
            return new SceneryHandle(this, path, backing, false)
            {
                File = file, Length = length, OpenedMetadata = metadata,
                Photo = photo, Cursor = photo is null ? null : new ReadCursor(),
                SeasonName = seasonName, SeasonBlockBytes = blockBytes,
            };
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    public SceneryFileMetadata Stat(VirtualPath path)
    {
        OverlayEntry entry = overlay.Open(path);
        return entry.Streamed is { } streamed ? Describe(streamed)
            : entry.Content is { } content ? VirtualMetadata(content.Length)
            : entry.Night is { } night ? VirtualMetadata(night.Layout.Length)
            : Directory.Exists(entry.Backing) ? Describe(new DirectoryInfo(entry.Backing!))
            : Describe(new FileInfo(entry.Backing!));
    }

    public SceneryFileMetadata Stat(SceneryHandle handle)
    {
        lock (handle.Gate)
        {
            CheckOpen(handle);
            return handle.Streamed is { } streamed ? Describe(streamed) : handle.OpenedMetadata;
        }
    }

    public int Read(SceneryHandle handle, long offset, Span<byte> destination)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        lock (handle.Gate)
        {
            CheckOpen(handle);
            if (handle.IsDirectory) throw new UnauthorizedAccessException("Cannot read a directory.");
            if (offset >= handle.Length || destination.IsEmpty) return 0;
            Span<byte> target = destination[..(int)Math.Min(destination.Length, handle.Length - offset)];
            if (handle.Streamed is { } streamed)
            {
                ReadAnswer answer = overlay.Streamer!.Read(streamed, handle.Cursor!, offset, target);
                Recolor(handle, target[..answer.Bytes], offset);
                LogTextureRead(handle.Path, offset, answer, streamed);
                return answer.Bytes;
            }

            int count;
            if (handle.Content is { } content)
            {
                content.AsSpan((int)offset, target.Length).CopyTo(target);
                count = target.Length;
            }
            else if (handle.Night is { } night)
            {
                count = night.Read(handle.Cursor!, offset, target);
            }
            else
            {
                count = RandomAccess.Read(handle.File!, target, offset);
                Recolor(handle, target[..count], offset);
            }

            if (handle.Photo is { } photo)
                LogTextureRead(handle.Path, offset, overlay.Streamer!.NoteFileRead(photo, handle.Cursor!, offset, count), photo);
            else
                readLog?.Read(new ReadRecord(package, handle.Path, offset, count));
            return count;
        }
    }

    public IReadOnlyList<SceneryDirectoryEntry> ListDirectory(SceneryHandle directory) => DirectorySnapshot(directory);

    internal SceneryDirectorySnapshot DirectorySnapshot(SceneryHandle directory)
    {
        lock (directory.Gate)
        {
            CheckOpen(directory);
            if (!directory.IsDirectory) throw new UnauthorizedAccessException("Cannot list a regular file.");
            return directory.Entries ??= new SceneryDirectorySnapshot(overlay.List(directory.Path), item =>
                item is FileInfo && overlay.TerrainDefinition(directory.Path.Child(item.Name)) is { } definition
                    ? VirtualMetadata(definition.Length)
                    : Describe(item));
        }
    }

    public void Close(SceneryHandle handle)
    {
        lock (handle.Gate)
        {
            CheckOwner(handle);
            if (handle.Closed) return;
            handle.Closed = true;
            handle.File?.Dispose();
            if (handle.Streamed is { } streamed) overlay.Streamer!.Closed(streamed);
        }
    }

    private void CheckOwner(SceneryHandle handle)
    {
        if (!ReferenceEquals(handle.Owner, this)) throw new ArgumentException("Handle belongs to a different filesystem.", nameof(handle));
    }

    private void CheckOpen(SceneryHandle handle)
    {
        CheckOwner(handle);
        ObjectDisposedException.ThrowIf(handle.Closed, handle);
    }

    private SceneryFileMetadata VirtualMetadata(long length) => new(false, length, _mountedAt, _mountedAt, _mountedAt);

    private SceneryFileMetadata Describe(StreamedTexture streamed)
    {
        DateTime version = TextureStreamer.VersionOf(streamed);
        return new(false, streamed.Layout.Length, _mountedAt, version, version);
    }

    private static SceneryFileMetadata Describe(FileSystemInfo item) => new(
        item is DirectoryInfo, item is FileInfo file ? file.Length : 0,
        item.CreationTimeUtc, item.LastAccessTimeUtc, item.LastWriteTimeUtc);

    /// <summary>Whether photo textures get any colour adjustment.</summary>
    private bool Recolours => seasons is not null || colours is not null;

    /// <summary>The season's colours, the contrast and the exposure for a photo texture's bytes (the cache keeps the colours as built).</summary>
    private void Recolor(SceneryHandle handle, Span<byte> data, long offset)
    {
        if (handle.SeasonBlockBytes == 0) return;
        PhotoColours.Apply(data, offset, handle.SeasonBlockBytes, seasons is not null ? seasons.TableFor(handle.SeasonName) : colours);
    }

    /// <summary>A photo texture file whose colours can change: square DXT1, DXT3 or DXT5, named like 21904_35824_BI16.dds.</summary>
    private (TextureName Name, int BlockBytes) SeasonTexture(VirtualPath path, SafeFileHandle? file)
    {
        if (!Recolours || file is null || !path.IsDds || !TextureName.TryParseFile(path.Name, out TextureName name)) return default;
        Span<byte> header = stackalloc byte[Dds.HeaderSize];
        if (RandomAccess.Read(file, header, 0) < Dds.HeaderSize || !header[..4].SequenceEqual("DDS "u8)) return default;
        int height = BinaryPrimitives.ReadInt32LittleEndian(header[12..]), width = BinaryPrimitives.ReadInt32LittleEndian(header[16..]);
        int blockBytes = ColourTable.BlockBytes(header.Slice(84, 4));
        return width == height && width > 0 && blockBytes > 0 ? (name, blockBytes) : default;
    }

    private void LogTextureRead(VirtualPath path, long offset, ReadAnswer answer, StreamedTexture texture) =>
        readLog?.Read(new ReadRecord(package, path, offset, answer.Bytes, answer.FirstMip, answer.LastMip,
            answer.Band?.ToString().ToLowerInvariant(), answer.Served?.ToString().ToLowerInvariant(), answer.WaitMs, answer.DistanceM,
            texture.SizeM, texture.Layout.Size, answer.Wanted));
}
