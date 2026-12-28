using System.Diagnostics;
using SkiaSharp;

namespace OrthoStreamXP.Tests;

[Collection(nameof(MacOsTelemetry))]
public sealed class MacOsPlatformTests(ITestOutputHelper output)
{
    [Fact(Skip = "Requires live Darwin telemetry", SkipUnless = nameof(IsMac))]
    public void Live_cpu_memory_storage_and_Skia_return_real_readings()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var metrics = new MacOsMetrics();
        var first = Assert.IsType<ValueTuple<long, long>>(metrics.Cpu());
        var second = Assert.IsType<ValueTuple<long, long>>(metrics.Cpu());
        Assert.InRange(second.Item1, first.Item1, second.Item2);
        Assert.True(second.Item2 >= first.Item2 && first.Item2 > 0);

        MemoryReading memory = Assert.IsType<MemoryReading>(metrics.Memory());
        nuint size = sizeof(ulong);
        Assert.Equal(0, DarwinNative.SysctlByName("hw.memsize", out ulong installed, ref size, 0, 0));
        Assert.Equal((nuint)sizeof(ulong), size);
        Assert.Equal((long)installed, memory.Total);
        Assert.InRange(memory.Available, 0, memory.Total);
        Assert.InRange(memory.LoadPercent, 0, 100);

        using var tree = new TempTree();
        long free = Assert.IsType<long>(new MacOsStorage(tree.Root).FreeBytes(tree.PathOf("missing/child")));
        Assert.True(free > 0);
        output.WriteLine($"CPU ticks {first} -> {second}, RAM {memory.Total} bytes, available {memory.Available}, load {memory.LoadPercent}%, free disk {free} bytes.");

        using var image = new SKBitmap(2, 3);
        using SKData png = image.Encode(SKEncodedImageFormat.Png, 100);
        using SKBitmap decoded = SKBitmap.Decode(png);
        Assert.Equal((2, 3), (decoded.Width, decoded.Height));
    }

    [Fact(Skip = "Requires live Mach ports", SkipUnless = nameof(IsMac))]
    public void Repeated_cpu_sampling_does_not_grow_host_port_references_or_virtual_memory()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var metrics = new MacOsMetrics();
        for (int i = 0; i < 200; i++) Assert.NotNull(metrics.Cpu());

        uint task = new DarwinMachMetrics().Task();
        uint host = DarwinNative.MachHostSelf();
        try
        {
            using Process process = Process.GetCurrentProcess();
            long vmBefore = process.VirtualMemorySize64;
            Assert.Equal(0, DarwinNative.MachPortGetRefs(task, host, 0, out uint before));
            for (int i = 0; i < 3000; i++) Assert.NotNull(metrics.Cpu());
            Assert.Equal(0, DarwinNative.MachPortGetRefs(task, host, 0, out uint after));
            process.Refresh();
            long vmGrowth = process.VirtualMemorySize64 - vmBefore;
            output.WriteLine($"3,000 CPU readings, host send references {before} -> {after}, virtual memory delta {vmGrowth} bytes.");
            Assert.Equal(before, after);
            Assert.True(vmGrowth < 64L * 1024 * 1024, $"Virtual memory grew by {vmGrowth} bytes.");
        }
        finally
        {
            Assert.Equal(0, DarwinNative.MachPortDeallocate(task, host));
        }
    }

    [Fact(Skip = "Requires a live Mac Metal device", SkipUnless = nameof(IsMac))]
    public void Live_Metal_device_reports_a_positive_graphics_working_set_budget()
    {
        if (!OperatingSystem.IsMacOS()) return;
        long budget = Assert.IsType<long>(Platform.Current.Metrics.GraphicsBudget());
        output.WriteLine($"Metal recommended maximum graphics working set {budget} bytes.");
        Assert.True(budget > 0);
    }

    public static bool IsMac => OperatingSystem.IsMacOS();
}

[CollectionDefinition(nameof(MacOsTelemetry), DisableParallelization = true)]
public sealed class MacOsTelemetry;
