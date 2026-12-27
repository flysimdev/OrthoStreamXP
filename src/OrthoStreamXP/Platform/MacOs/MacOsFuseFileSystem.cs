using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using OrthoStreamXP.Scenery;

namespace OrthoStreamXP;

internal sealed unsafe class MacOsFuseFileSystem(SceneryFileOperations files, Action<int> ended)
{
    internal const int NotFound = -2, IoError = -5, BadHandle = -9, AccessDenied = -13,
        NotDirectory = -20, IsDirectory = -21, Invalid = -22, Overflow = -84;

    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly HashSet<string> HiddenNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".DS_Store", ".Spotlight-V100", ".Trashes", ".fseventsd", ".TemporaryItems",
    };

    private readonly ConcurrentDictionary<ulong, OpenFile> _handles = new();
    private long _nextHandle;

    private sealed class OpenFile(SceneryHandle handle)
    {
        public SceneryHandle Handle { get; } = handle;
        public Lock Gate { get; } = new();
        public int[]? VisibleEntries { get; set; }
    }

    internal static FuseCallbacks Callbacks => new()
    {
        Abi = 1,
        Bytes = (uint)sizeof(FuseCallbacks),
        Stat = &StatCallback,
        Open = &OpenCallback,
        Read = &ReadCallback,
        List = &ListCallback,
        Close = &CloseCallback,
        Ended = &EndedCallback,
    };

    private static MacOsFuseFileSystem Get(nint context) => (MacOsFuseFileSystem)GCHandle.FromIntPtr(context).Target!;

    private static bool Hidden(string name) => name.StartsWith("._", StringComparison.Ordinal) || HiddenNames.Contains(name);

    private static bool IsChild(string name) =>
        name.Length > 0 && name is not "." and not ".." && name.AsSpan().IndexOfAny('/', '\\', ':') < 0 && !name.Contains('\0');

    private static VirtualPath? Parse(byte* path)
    {
        if (path is null) throw new ArgumentException("A path is required.");
        string name = Utf8.GetString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(path));
        if (!name.StartsWith('/') || name.Contains('\\')) throw new ArgumentException("Invalid Darwin path.");
        VirtualPath parsed = VirtualPath.Parse(name);
        return parsed.Parts.Any(Hidden) ? null : parsed;
    }

    internal static FuseMetadata Metadata(SceneryFileMetadata stat) => new()
    {
        Size = stat.Length,
        CreatedTicks = stat.CreatedUtc.Ticks - DateTime.UnixEpoch.Ticks,
        AccessedTicks = stat.AccessedUtc.Ticks - DateTime.UnixEpoch.Ticks,
        WrittenTicks = stat.WrittenUtc.Ticks - DateTime.UnixEpoch.Ticks,
        Directory = stat.IsDirectory ? 1u : 0u,
    };

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int StatCallback(nint context, byte* path, ulong id, FuseMetadata* output)
    {
        if (output is null) return Invalid;
        *output = default;
        try
        {
            return Get(context).Stat(path, id, out *output);
        }
        catch (Exception ex)
        {
            return Error(ex);
        }
    }

    internal int Stat(byte* path, ulong id, out FuseMetadata output)
    {
        output = default;
        if (id != 0)
        {
            if (!_handles.TryGetValue(id, out OpenFile? open)) return BadHandle;
            output = Metadata(files.Stat(open.Handle));
        }
        else
        {
            if (Parse(path) is not { } parsed) return NotFound;
            output = Metadata(files.Stat(parsed));
        }
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OpenCallback(nint context, byte* path, uint directory, ulong* id)
    {
        if (id is null) return Invalid;
        *id = 0;
        try
        {
            return Get(context).Open(path, directory, out *id);
        }
        catch (Exception ex)
        {
            return Error(ex);
        }
    }

    internal int Open(byte* path, uint directory, out ulong id)
    {
        id = 0;
        if (directory > 1) return Invalid;
        if (Parse(path) is not { } parsed) return NotFound;
        SceneryHandle handle = files.Open(parsed);
        try
        {
            if (handle.IsDirectory != (directory == 1)) return handle.IsDirectory ? IsDirectory : NotDirectory;
            ulong key = unchecked((ulong)Interlocked.Increment(ref _nextHandle));
            if (key == 0 || !_handles.TryAdd(key, new OpenFile(handle))) return Overflow;
            id = key;
            return 0;
        }
        finally
        {
            if (id == 0) files.Close(handle);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int ReadCallback(nint context, ulong id, long offset, byte* destination, uint length)
    {
        try
        {
            if (offset < 0 || (destination is null && length != 0)) return Invalid;
            if (length > int.MaxValue) return Overflow;
            return Get(context).Read(id, offset, new Span<byte>(destination, (int)length));
        }
        catch (Exception ex)
        {
            return Error(ex);
        }
    }

    internal int Read(ulong id, long offset, Span<byte> destination)
    {
        if (offset < 0) return Invalid;
        if (!_handles.TryGetValue(id, out OpenFile? open)) return BadHandle;
        if (open.Handle.IsDirectory) return IsDirectory;
        return files.Read(open.Handle, offset, destination);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int ListCallback(nint context, ulong id, long offset, nint sink,
        delegate* unmanaged[Cdecl]<nint, byte*, FuseMetadata*, long, int> emit)
    {
        try
        {
            if (offset < 0 || emit == null) return Invalid;
            return Get(context).List(id, offset, sink, emit);
        }
        catch (Exception ex)
        {
            return Error(ex);
        }
    }

    internal int List(ulong id, long offset, nint sink,
        delegate* unmanaged[Cdecl]<nint, byte*, FuseMetadata*, long, int> emit)
    {
        if (offset < 0 || emit == null) return Invalid;
        if (!_handles.TryGetValue(id, out OpenFile? open)) return BadHandle;
        if (!open.Handle.IsDirectory) return NotDirectory;
        SceneryDirectorySnapshot snapshot = files.DirectorySnapshot(open.Handle);
        int[] visible;
        lock (open.Gate)
        {
            visible = open.VisibleEntries ??= [.. Enumerable.Range(0, snapshot.Count).Where(index =>
            {
                string name = snapshot.NameAt(index);
                return IsChild(name) && !Hidden(name);
            })];
        }
        FuseMetadata directory = Metadata(files.Stat(open.Handle));
        long count = visible.LongLength + 2;
        for (long index = offset; index < count; index++)
        {
            string name;
            FuseMetadata info;
            if (index < 2)
            {
                name = index == 0 ? "." : "..";
                info = directory;
            }
            else
            {
                var entry = snapshot[visible[index - 2]];
                name = entry.Name;
                info = Metadata(entry.Metadata);
            }
            int result = Emit(sink, emit, name, &info, index + 1);
            if (result != 0) return Math.Min(0, result);
        }
        return 0;
    }

    private static int Emit(nint sink, delegate* unmanaged[Cdecl]<nint, byte*, FuseMetadata*, long, int> emit,
        string name, FuseMetadata* info, long next)
    {
        int size = Utf8.GetByteCount(name) + 1;
        Span<byte> bytes = size <= 1024 ? stackalloc byte[size] : new byte[size];
        Utf8.GetBytes(name, bytes);
        bytes[^1] = 0;
        fixed (byte* pointer = bytes) return emit(sink, pointer, info, next);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int CloseCallback(nint context, ulong id)
    {
        try
        {
            return Get(context).Close(id);
        }
        catch (Exception ex)
        {
            return Error(ex);
        }
    }

    internal int Close(ulong id)
    {
        if (!_handles.TryRemove(id, out OpenFile? open)) return BadHandle;
        files.Close(open.Handle);
        return 0;
    }

    internal void Drain()
    {
        foreach (ulong id in _handles.Keys)
        {
            try { Close(id); }
            catch (Exception ex) { LogSafely(ex); }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void EndedCallback(nint context, int status)
    {
        try { Get(context).NotifyEnded(status); }
        catch (Exception ex) { LogSafely(ex); }
    }

    private void NotifyEnded(int status) => ended(status);

    internal static int Error(Exception ex) => ex switch
    {
        NtStatusException { Status: NtStatus.ObjectNameNotFound } or FileNotFoundException or DirectoryNotFoundException => NotFound,
        NtStatusException { Status: NtStatus.AccessDenied } or UnauthorizedAccessException => AccessDenied,
        ObjectDisposedException => BadHandle,
        ArgumentException => Invalid,
        OverflowException => Overflow,
        _ => LogSafely(ex),
    };

    private static int LogSafely(Exception ex)
    {
        try { Log.Error("macOS filesystem callback failed", ex); }
        catch (Exception) { /* Never unwind through libfuse. */ }
        return IoError;
    }
}
