using System.Runtime.InteropServices;

namespace OrthoStreamXP;

[StructLayout(LayoutKind.Sequential)]
internal struct StatVfs
{
    public ulong BlockSize, FragmentSize;
    public uint Blocks, BlocksFree, BlocksAvailable, Files, FilesFree, FilesAvailable;
    public ulong FileSystemId, Flags, NameMax;

    public readonly long? AvailableBytes() =>
        BlocksAvailable != uint.MaxValue && FragmentSize > 0 && FragmentSize <= long.MaxValue
        && BlocksAvailable <= (ulong)long.MaxValue / FragmentSize
            ? (long)(BlocksAvailable * FragmentSize) : null;
}

[StructLayout(LayoutKind.Sequential)]
internal struct AttrList
{
    public ushort BitmapCount, Reserved;
    public uint Common, Volume, Directory, File, Fork;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VolumeReply
{
    public uint Length;
    public uint Format, Interfaces, Capability2, Capability3;
    public uint ValidFormat, ValidInterfaces, Valid2, Valid3;
}

[StructLayout(LayoutKind.Explicit, Size = 144)]
internal struct DarwinStat
{
    [FieldOffset(0)] public int Device;
    [FieldOffset(4)] public ushort Mode;
    [FieldOffset(8)] public ulong Inode;
    [FieldOffset(16)] public uint User;

    public readonly int Kind => Mode & 0xf000;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VmStatistics64
{
    public const uint WordCount = 38;
    public uint FreeCount, ActiveCount, InactiveCount, WireCount;
    public ulong ZeroFillCount, Reactivations, PageIns, PageOuts, Faults, CowFaults, Lookups, Hits, Purges;
    public uint PurgeableCount, SpeculativeCount;
    public ulong Decompressions, Compressions, SwapIns, SwapOuts;
    public uint CompressorPageCount, ThrottledCount, ExternalPageCount, InternalPageCount;
    public ulong TotalUncompressedPagesInCompressor;

    public readonly MemoryReading? Reading(uint count, ulong total, nuint pageSize)
    {
        if (count is < 24 or > WordCount || total is 0 or > long.MaxValue || pageSize == 0) return null;
        // FreeCount already includes speculative pages. Purgeable pages can overlap the queues counted here.
        ulong pages = (ulong)FreeCount + InactiveCount;
        if (pages > ulong.MaxValue / pageSize) return null;
        long available = (long)Math.Min(total, checked(pages * pageSize));
        int load = (int)Math.Clamp(100.0 * (total - (ulong)available) / total, 0, 100);
        return new((long)total, available, load);
    }
}

internal static class CpuTicks
{
    public static bool ValidCount(uint processors, uint words) =>
        processors != 0 && words <= int.MaxValue && (ulong)processors * 4 == words;

    public static bool Regressed(ReadOnlySpan<uint> before, ReadOnlySpan<uint> after)
    {
        for (int i = 0; i < after.Length; i++)
            if (after[i] < before[i]) return true;
        return false;
    }

    public static (long Idle, long Total) Sum(ReadOnlySpan<uint> ticks)
    {
        long idle = 0, total = 0;
        for (int i = 0; i < ticks.Length; i += 4)
        {
            idle += ticks[i + 2];
            total += (long)ticks[i] + ticks[i + 1] + ticks[i + 2] + ticks[i + 3];
        }
        return (idle, total);
    }
}
