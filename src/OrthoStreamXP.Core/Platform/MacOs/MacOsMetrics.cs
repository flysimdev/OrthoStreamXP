using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OrthoStreamXP;

[SupportedOSPlatform("macos")]
internal sealed class MacOsMetrics(IMachMetrics mach) : IMetrics
{
    private readonly Lock _gate = new();
    private readonly HashSet<string> _failures = new(StringComparer.Ordinal);
    private uint[]? _previous;
    private uint _task;
    private ulong _memorySize;
    private nuint _pageSize;

    public MacOsMetrics() : this(new DarwinMachMetrics()) { }

    public unsafe (long Idle, long Total)? Cpu()
    {
        lock (_gate)
        {
            return WithHost<(long Idle, long Total)>("CPU sampling", host =>
            {
                int status = mach.ProcessorInfo(host, out uint processors, out nint data, out uint count);
                if (status != 0) return Failed<(long, long)>("host_processor_info", status);
                try
                {
                    if (data == 0 || !CpuTicks.ValidCount(processors, count))
                        return Failed<(long, long)>("host_processor_info layout", count);
                    var ticks = new ReadOnlySpan<uint>((void*)data, (int)count);
                    bool changed = _previous is not null
                        && (_previous.Length != ticks.Length || CpuTicks.Regressed(_previous, ticks));
                    if (_previous?.Length != ticks.Length) _previous = new uint[ticks.Length];
                    ticks.CopyTo(_previous);
                    return changed ? null : CpuTicks.Sum(ticks);
                }
                finally
                {
                    if (data != 0) CheckCleanup("vm_deallocate", mach.DeallocateMemory(_task, (nuint)data, checked((nuint)count * sizeof(uint))));
                }
            });
        }
    }

    public MemoryReading? Memory()
    {
        lock (_gate)
        {
            return WithHost<MemoryReading>("memory sampling", host =>
            {
                if (_memorySize == 0)
                {
                    nuint size = sizeof(ulong);
                    int status = mach.MemorySize(out ulong bytes, ref size);
                    if (status != 0) return Failed<MemoryReading>("sysctlbyname(hw.memsize)", status);
                    if (size != sizeof(ulong) || bytes is 0 or > long.MaxValue)
                        return Failed<MemoryReading>("hw.memsize layout", size);
                    _memorySize = bytes;
                }
                if (_pageSize == 0)
                {
                    int status = mach.PageSize(host, out nuint page);
                    if (status != 0 || page == 0) return Failed<MemoryReading>("host_page_size", status);
                    _pageSize = page;
                }

                VmStatistics64 vm = default;
                uint count = VmStatistics64.WordCount;
                int result = mach.Statistics(host, ref vm, ref count);
                if (result != 0) return Failed<MemoryReading>("host_statistics64", result);
                return vm.Reading(count, _memorySize, _pageSize)
                    ?? Failed<MemoryReading>("host_statistics64 layout", count);
            });
        }
    }

    public long? GraphicsBudget()
    {
        lock (_gate)
        {
            try
            {
                return MetalBudget.Read(ObjCRuntime.PushPool, ObjCRuntime.CreateDefaultMetalDevice,
                    MetalWorkingSet, ObjCRuntime.Release, ObjCRuntime.PopPool);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException
                                           or TypeInitializationException)
            {
                return Failed<long>("Metal working-set budget", ex.Message);
            }
        }
    }

    private static class MetalSelectors
    {
        internal static readonly nint RecommendedMaxWorkingSetSize = ObjCRuntime.Selector("recommendedMaxWorkingSetSize");
    }

    private static ulong? MetalWorkingSet(nint device)
    {
        nint selector = MetalSelectors.RecommendedMaxWorkingSetSize;
        return ObjCRuntime.Supports(device, selector) ? ObjCRuntime.Bytes(device, selector) : null;
    }

    private T? WithHost<T>(string operation, Func<uint, T?> read) where T : struct
    {
        try
        {
            if (_task == 0) _task = mach.Task();
            if (_task == 0) return Failed<T>("mach_task_self_", "unavailable");
            uint host = mach.Host();
            if (host == 0) return Failed<T>("mach_host_self", "unavailable");
            try
            {
                return read(host);
            }
            finally
            {
                CheckCleanup("mach_port_deallocate", mach.DeallocatePort(_task, host));
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or OverflowException)
        {
            return Failed<T>(operation, ex.Message);
        }
    }

    private void CheckCleanup(string operation, int result)
    {
        if (result != 0) _ = Failed<int>(operation, result);
    }

    private T? Failed<T>(string operation, object status) where T : struct
    {
        if (_failures.Add(operation)) Log.Warning($"macOS {operation} failed ({status}).");
        return null;
    }
}

internal interface IMachMetrics
{
    uint Task();
    uint Host();
    int DeallocatePort(uint task, uint port);
    int ProcessorInfo(uint host, out uint processors, out nint data, out uint count);
    int DeallocateMemory(uint task, nuint address, nuint length);
    int MemorySize(out ulong bytes, ref nuint size);
    int PageSize(uint host, out nuint size);
    int Statistics(uint host, ref VmStatistics64 vm, ref uint count);
}

[SupportedOSPlatform("macos")]
internal sealed class DarwinMachMetrics : IMachMetrics
{
    public uint Task()
    {
        if (!NativeLibrary.TryLoad(DarwinNative.Lib, out nint library)) return 0;
        try
        {
            return NativeLibrary.TryGetExport(library, "mach_task_self_", out nint address)
                ? unchecked((uint)Marshal.ReadInt32(address)) : 0;
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

    public uint Host() => DarwinNative.MachHostSelf();
    public int DeallocatePort(uint task, uint port) => DarwinNative.MachPortDeallocate(task, port);
    public int ProcessorInfo(uint host, out uint processors, out nint data, out uint count) =>
        DarwinNative.HostProcessorInfo(host, 2, out processors, out data, out count);
    public int DeallocateMemory(uint task, nuint address, nuint length) => DarwinNative.VmDeallocate(task, address, length);
    public int MemorySize(out ulong bytes, ref nuint size) =>
        DarwinNative.SysctlByName("hw.memsize", out bytes, ref size, 0, 0) == 0 ? 0 : Marshal.GetLastPInvokeError();
    public int PageSize(uint host, out nuint size) => DarwinNative.HostPageSize(host, out size);
    public int Statistics(uint host, ref VmStatistics64 vm, ref uint count) => DarwinNative.HostStatistics64(host, 4, ref vm, ref count);
}
