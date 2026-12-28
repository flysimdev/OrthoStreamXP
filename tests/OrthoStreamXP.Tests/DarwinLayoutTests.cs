using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace OrthoStreamXP.Tests;

public sealed class DarwinLayoutTests
{
    [Fact]
    public void Darwin_storage_layouts_match_the_LP64_SDK()
    {
        Assert.Equal(64, Unsafe.SizeOf<StatVfs>());
        Offset<StatVfs>(nameof(StatVfs.FragmentSize), 8);
        Offset<StatVfs>(nameof(StatVfs.BlocksAvailable), 24);
        Offset<StatVfs>(nameof(StatVfs.FileSystemId), 40);
        Assert.Equal(24, Unsafe.SizeOf<AttrList>());
        Offset<AttrList>(nameof(AttrList.Volume), 8);
        Assert.Equal(36, Unsafe.SizeOf<VolumeReply>());
        Offset<VolumeReply>(nameof(VolumeReply.ValidFormat), 20);
        Assert.Equal(144, Unsafe.SizeOf<DarwinStat>());
        Offset<DarwinStat>(nameof(DarwinStat.Mode), 4);
        Offset<DarwinStat>(nameof(DarwinStat.Inode), 8);
        Offset<DarwinStat>(nameof(DarwinStat.User), 16);
        Assert.Equal(4096L * 100, new StatVfs { FragmentSize = 4096, BlocksAvailable = 100 }.AvailableBytes());
        Assert.Equal(0, new StatVfs { FragmentSize = 4096 }.AvailableBytes());
        Assert.Null(new StatVfs { FragmentSize = 4096, BlocksAvailable = uint.MaxValue }.AvailableBytes());
    }

    [Theory]
    [InlineData(4096)]
    [InlineData(16384)]
    public void Vm_prefix_accounts_for_reclaimable_memory_once(int page)
    {
        Assert.Equal(152, Unsafe.SizeOf<VmStatistics64>());
        Offset<VmStatistics64>(nameof(VmStatistics64.InactiveCount), 8);
        Offset<VmStatistics64>(nameof(VmStatistics64.PurgeableCount), 88);
        Offset<VmStatistics64>(nameof(VmStatistics64.SpeculativeCount), 92);
        Offset<VmStatistics64>(nameof(VmStatistics64.Decompressions), 96);
        Offset<VmStatistics64>(nameof(VmStatistics64.TotalUncompressedPagesInCompressor), 144);

        const ulong total = 2_000_000_000;
        var vm = new VmStatistics64 { FreeCount = 100, InactiveCount = 200, SpeculativeCount = 50, PurgeableCount = 40 };
        MemoryReading reading = Assert.IsType<MemoryReading>(vm.Reading(24, total, (nuint)page));
        Assert.Equal(300L * page, reading.Available);
        Assert.Null(vm.Reading(23, total, (nuint)page));
        Assert.Null(vm.Reading(39, total, (nuint)page));
        Assert.Null(vm.Reading(38, total, nuint.MaxValue));
        Assert.Equal(new MemoryReading(100, 100, 0), vm.Reading(38, 100, (nuint)page));
    }

    [Fact]
    public void Cpu_words_are_unsigned_and_layout_is_bounded()
    {
        Assert.True(CpuTicks.ValidCount(2, 8));
        Assert.False(CpuTicks.ValidCount(0, 0));
        Assert.False(CpuTicks.ValidCount(0x40000001, 4));
        Assert.False(CpuTicks.ValidCount(0x20000000, 0x80000000));
        Assert.Equal((2L * uint.MaxValue, 2L * uint.MaxValue + 10), CpuTicks.Sum([1, 2, uint.MaxValue, 3, 1, 2, uint.MaxValue, 1]));
        Assert.True(CpuTicks.Regressed([uint.MaxValue, 2, 4, 5], [0, 100, 100, 100]));
    }

    [Fact(Skip = "Requires macOS telemetry adapter", SkipUnless = nameof(MacOsPlatformTests.IsMac), SkipType = typeof(MacOsPlatformTests))]
    public void Mach_resources_are_released_on_invalid_replies_and_samples_rebaseline()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var mach = new ScriptedMach();
        var metrics = new MacOsMetrics(mach);
        Assert.NotNull(metrics.Cpu());
        mach.Ticks = 5;
        Assert.Null(metrics.Cpu());
        mach.Ticks = 7;
        Assert.NotNull(metrics.Cpu());
        mach.Words = 3;
        Assert.Null(metrics.Cpu());
        mach.CpuStatus = 4;
        Assert.Null(metrics.Cpu());
        Assert.Equal(4, mach.MemoryReleases);
        Assert.Equal(5, mach.PortReleases);

        Assert.NotNull(metrics.Memory());
        Assert.NotNull(metrics.Memory());
        Assert.Equal(1, mach.MemorySizeReads);
        Assert.Equal(1, mach.PageSizeReads);
        Assert.Equal(7, mach.PortReleases);
    }

    [Theory]
    [InlineData(false, null, null)]
    [InlineData(true, null, null)]
    [InlineData(true, 0UL, null)]
    [InlineData(true, ulong.MaxValue, null)]
    [InlineData(true, 8192UL, 8192L)]
    public void Metal_releases_a_created_device_before_popping_the_pool(bool hasDevice, ulong? bytes, long? expected)
    {
        var calls = new List<string>();
        long? budget = MetalBudget.Read(
            () => { calls.Add("push"); return 12; },
            () => { calls.Add("create"); return hasDevice ? 34 : 0; },
            device => { Assert.Equal(34, device); calls.Add("query"); return bytes; },
            device => { Assert.Equal(34, device); calls.Add("release"); },
            pool => { Assert.Equal(12, pool); calls.Add("pop"); });
        Assert.Equal(expected, budget);
        string[] order = hasDevice ? ["push", "create", "query", "release", "pop"] : ["push", "create", "pop"];
        Assert.Equal(order, calls);
    }

    [Fact]
    public void Metal_also_releases_the_device_when_the_query_throws()
    {
        var calls = new List<string>();
        Assert.Throws<InvalidOperationException>(() => MetalBudget.Read(() => 12, () => 34,
            _ => throw new InvalidOperationException(), _ => calls.Add("release"), _ => calls.Add("pop")));
        Assert.Equal(["release", "pop"], calls);
    }

    private static void Offset<T>(string field, int expected) where T : struct =>
        Assert.Equal(expected, Marshal.OffsetOf<T>(field).ToInt32());

    private sealed class ScriptedMach : IMachMetrics
    {
        public int Ticks { get; set; } = 30;
        public uint Words { get; set; } = 4;
        public int CpuStatus { get; set; }
        public int MemoryReleases { get; private set; }
        public int PortReleases { get; private set; }
        public int MemorySizeReads { get; private set; }
        public int PageSizeReads { get; private set; }

        public uint Task() => 1;
        public uint Host() => 2;
        public int DeallocatePort(uint task, uint port)
        {
            Assert.Equal(1u, task);
            Assert.Equal(2u, port);
            PortReleases++;
            return 0;
        }

        public int ProcessorInfo(uint host, out uint processors, out nint data, out uint count)
        {
            processors = 1;
            count = Words;
            data = 0;
            if (CpuStatus != 0) return CpuStatus;
            data = Marshal.AllocHGlobal(4 * sizeof(int));
            Marshal.Copy([Ticks, 1, 2, 3], 0, data, 4);
            return 0;
        }

        public int DeallocateMemory(uint task, nuint address, nuint length)
        {
            Assert.Equal((nuint)Words * sizeof(int), length);
            Marshal.FreeHGlobal((nint)address);
            MemoryReleases++;
            return 0;
        }

        public int MemorySize(out ulong bytes, ref nuint size)
        {
            Assert.Equal((nuint)sizeof(ulong), size);
            MemorySizeReads++;
            bytes = 1024 * 1024;
            return 0;
        }

        public int PageSize(uint host, out nuint size)
        {
            PageSizeReads++;
            size = 16384;
            return 0;
        }

        public int Statistics(uint host, ref VmStatistics64 vm, ref uint count)
        {
            Assert.Equal(VmStatistics64.WordCount, count);
            vm.FreeCount = 32;
            return 0;
        }
    }
}
