using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace OrthoStreamXP;

[StructLayout(LayoutKind.Sequential)]
internal struct FuseMetadata
{
    public long Size;
    public long CreatedTicks, AccessedTicks, WrittenTicks;
    public uint Directory, Reserved;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct FuseCallbacks
{
    public uint Abi, Bytes;
    public delegate* unmanaged[Cdecl]<nint, byte*, ulong, FuseMetadata*, int> Stat;
    public delegate* unmanaged[Cdecl]<nint, byte*, uint, ulong*, int> Open;
    public delegate* unmanaged[Cdecl]<nint, ulong, long, byte*, uint, int> Read;
    public delegate* unmanaged[Cdecl]<nint, ulong, long, nint, delegate* unmanaged[Cdecl]<nint, byte*, FuseMetadata*, long, int>, int> List;
    public delegate* unmanaged[Cdecl]<nint, ulong, int> Close;
    public delegate* unmanaged[Cdecl]<nint, int, void> Ended;
}

[SupportedOSPlatform("macos")]
internal static unsafe partial class MacOsFuseNative
{
    private const string Library = "liborthostreamxp_fuse";

    [LibraryImport(Library, EntryPoint = "osxp_fuse_detect")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int DetectNative(byte* name, uint capacity);

    [LibraryImport(Library, EntryPoint = "osxp_fuse_mount", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int MountNative(string mountpoint, string label, uint threads,
        FuseCallbacks* callbacks, nint context, out nint session, byte* error, uint capacity);

    [LibraryImport(Library, EntryPoint = "osxp_fuse_unmount")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int Unmount(nint session);

    internal static void Mount(string mountpoint, string label, uint threads, nint context, out nint session)
    {
        FuseCallbacks callbacks = MacOsFuseFileSystem.Callbacks;
        Span<byte> error = stackalloc byte[2048];
        error[0] = 0;
        try
        {
            fixed (byte* buffer = error)
            {
                int result = MountNative(mountpoint, label, threads, &callbacks, context, out session, buffer, (uint)error.Length);
                if (result == 0) return;
                string details = Decode(error);
                string advice = result switch
                {
                    -1 or -13 => " Check driver approval in System Settings and access to Network Volumes.",
                    -16 or -17 => " The mount point path must not already exist. Verify and eject any stale volume, then remove its empty folder.",
                    _ => "",
                };
                throw new IOException($"macOS could not mount '{mountpoint}' (Darwin errno {-result}). {details}{advice}");
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            throw new IOException($"The bundled macOS filesystem bridge could not load for '{mountpoint}'. Reinstall OrthoStreamXP for this Mac.", ex);
        }
    }

    internal static (int Backend, string Message) Detect()
    {
        Span<byte> buffer = stackalloc byte[2048];
        fixed (byte* name = buffer)
        {
            int backend = DetectNative(name, (uint)buffer.Length);
            return (backend, Decode(buffer));
        }
    }

    internal static string Decode(ReadOnlySpan<byte> message)
    {
        int length = message.IndexOf((byte)0);
        return Encoding.UTF8.GetString(length < 0 ? message : message[..length]);
    }
}
