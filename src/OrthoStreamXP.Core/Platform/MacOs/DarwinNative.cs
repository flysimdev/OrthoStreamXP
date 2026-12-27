using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OrthoStreamXP;

[SupportedOSPlatform("macos")]
internal static partial class DarwinNative
{
    internal const string Lib = "/usr/lib/libSystem.B.dylib";
    internal const int Missing = 2, DirectoryKind = 0x4000, RegularKind = 0x8000, LinkKind = 0xa000, SocketKind = 0xc000;

    [LibraryImport(Lib, EntryPoint = "getfsstat", SetLastError = true)]
    private static partial int GetFsStatArm(nint entries, int size, int flags);

    [LibraryImport(Lib, EntryPoint = "getfsstat$INODE64", SetLastError = true)]
    private static partial int GetFsStatIntel(nint entries, int size, int flags);

    internal static int GetFsStat(nint entries, int size, int flags) => RuntimeInformation.ProcessArchitecture == Architecture.X64
        ? GetFsStatIntel(entries, size, flags) : GetFsStatArm(entries, size, flags);

    [LibraryImport(Lib, EntryPoint = "statvfs", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int StatVfs(string path, out StatVfs data);

    [LibraryImport(Lib, EntryPoint = "getattrlist", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int GetAttrList(string path, ref AttrList request, out VolumeReply reply, nuint length, uint options);

    [LibraryImport(Lib, EntryPoint = "realpath$DARWIN_EXTSN", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint RealPath(string path, nint buffer);

    [LibraryImport(Lib, EntryPoint = "free")]
    internal static partial void Free(nint pointer);

    [LibraryImport(Lib, EntryPoint = "lstat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int LStatArm(string path, out DarwinStat data);

    [LibraryImport(Lib, EntryPoint = "lstat$INODE64", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int LStatIntel(string path, out DarwinStat data);

    internal static int LStat(string path, out DarwinStat data) => RuntimeInformation.ProcessArchitecture == Architecture.X64
        ? LStatIntel(path, out data) : LStatArm(path, out data);

    [LibraryImport(Lib, EntryPoint = "mach_host_self")]
    internal static partial uint MachHostSelf();

    [LibraryImport(Lib, EntryPoint = "mach_port_deallocate")]
    internal static partial int MachPortDeallocate(uint task, uint name);

    [LibraryImport(Lib, EntryPoint = "host_processor_info")]
    internal static partial int HostProcessorInfo(uint host, int flavor, out uint processors, out nint data, out uint count);

    [LibraryImport(Lib, EntryPoint = "vm_deallocate")]
    internal static partial int VmDeallocate(uint task, nuint address, nuint bytes);

    [LibraryImport(Lib, EntryPoint = "host_page_size")]
    internal static partial int HostPageSize(uint host, out nuint bytes);

    [LibraryImport(Lib, EntryPoint = "host_statistics64")]
    internal static partial int HostStatistics64(uint host, int flavor, ref VmStatistics64 data, ref uint count);

    [LibraryImport(Lib, EntryPoint = "sysctlbyname", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int SysctlByName(string name, out ulong value, ref nuint size, nint newValue, nuint newSize);

    [LibraryImport(Lib, EntryPoint = "mach_port_get_refs")]
    internal static partial int MachPortGetRefs(uint task, uint name, int right, out uint references);

    [LibraryImport(Lib, EntryPoint = "geteuid")]
    internal static partial uint EffectiveUserId();

    [LibraryImport(Lib, EntryPoint = "flock", SetLastError = true)]
    internal static partial int Flock(SafeFileHandle handle, int operation);

    [LibraryImport(Lib, EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int OpenExisting(string path, int flags);

    [LibraryImport(Lib, EntryPoint = "mkstemp", SetLastError = true)]
    internal static unsafe partial int MakeTemporaryFile(byte* template);

    [LibraryImport(Lib, EntryPoint = "link", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int Link(string existing, string newPath);

    [LibraryImport(Lib, EntryPoint = "fstat", SetLastError = true)]
    private static partial int FStatArm(SafeFileHandle handle, out DarwinStat data);

    [LibraryImport(Lib, EntryPoint = "fstat$INODE64", SetLastError = true)]
    private static partial int FStatIntel(SafeFileHandle handle, out DarwinStat data);

    internal static int FStat(SafeFileHandle handle, out DarwinStat data) => RuntimeInformation.ProcessArchitecture == Architecture.X64
        ? FStatIntel(handle, out data) : FStatArm(handle, out data);
}
