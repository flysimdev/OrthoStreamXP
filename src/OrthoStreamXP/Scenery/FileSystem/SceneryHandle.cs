using Microsoft.Win32.SafeHandles;
using OrthoStreamXP.Textures;

namespace OrthoStreamXP.Scenery;

internal sealed class SceneryHandle(SceneryFileOperations owner, VirtualPath path, string backing, bool isDirectory)
{
    public VirtualPath Path { get; } = path;
    public string Backing { get; } = backing;
    public bool IsDirectory { get; } = isDirectory;
    public SafeFileHandle? File { get; init; }
    /// <summary>Fixed while open: replacements are renamed over the path, never written in place.</summary>
    public long Length { get; init; }
    internal SceneryFileOperations Owner { get; } = owner;
    internal Lock Gate { get; } = new();
    internal bool Closed { get; set; }
    internal SceneryFileMetadata OpenedMetadata { get; init; }
    internal SceneryDirectorySnapshot? Entries { get; set; }
    /// <summary>A texture served level by level (no backing file), and the levels this handle was given.</summary>
    public StreamedTexture? Streamed { get; init; }
    /// <summary>A terrain definition made in memory (no backing file).</summary>
    public byte[]? Content { get; init; }
    /// <summary>A night texture painted as X-Plane reads it (no backing file).</summary>
    public NightTexture? Night { get; init; }
    /// <summary>A photo texture X-Plane gets as a finished file: its reads are still paging evidence.</summary>
    public StreamedTexture? Photo { get; init; }
    public ReadCursor? Cursor { get; init; }
    /// <summary>A photo texture whose colours change as it is read: its name and colour-block size (8 or 16); 0 bytes: left as it is.</summary>
    public TextureName SeasonName { get; init; }
    public int SeasonBlockBytes { get; init; }
}

