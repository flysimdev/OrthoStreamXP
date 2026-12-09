using OrthoStreamXP.Textures;

namespace OrthoStreamXP.Tests;

/// <summary>When Windows runs short of memory the kept build pictures are let go; nothing else changes.</summary>
public sealed class MemoryPressureTests
{
    private const long Gb = 1L << 30;

    [Theory]
    [InlineData(50, 8 * Gb, (int)MemoryPressure.Normal)]
    [InlineData(80, 3 * Gb, (int)MemoryPressure.Moderate)]
    [InlineData(88, 2 * Gb, (int)MemoryPressure.High)]
    [InlineData(60, Gb, (int)MemoryPressure.High)] // little left on a small machine, whatever the load
    [InlineData(94, 2 * Gb, (int)MemoryPressure.Critical)]
    [InlineData(70, Gb / 2, (int)MemoryPressure.Critical)]
    public void Levels_follow_the_load_and_what_is_left(int load, long available, int expected) =>
        Assert.Equal((MemoryPressure)expected, MemoryPressureMonitor.Classify(load, available));

    [Fact]
    public void A_level_is_left_only_clear_of_its_threshold()
    {
        Assert.Equal(MemoryPressure.High, MemoryPressureMonitor.Next(MemoryPressure.High, 87, 4 * Gb));
        Assert.Equal(MemoryPressure.Moderate, MemoryPressureMonitor.Next(MemoryPressure.High, 84, 4 * Gb));
        Assert.Equal(MemoryPressure.Normal, MemoryPressureMonitor.Next(MemoryPressure.High, 50, 8 * Gb));
        Assert.Equal(MemoryPressure.Critical, MemoryPressureMonitor.Next(MemoryPressure.Normal, 95, 4 * Gb));
    }

    [Fact]
    public void Idle_kept_pictures_go_when_memory_is_short_and_stay_otherwise()
    {
        var time = new ManualTime();
        var pool = new BuildBufferPool(1000, time);
        pool.Return(pool.Rent(400));
        time.Advance(MemoryPressureMonitor.KeepWhileBuilding);
        (int, long)? memory = (82, 3 * Gb);
        using var monitor = Monitor(pool, () => memory, time);

        monitor.Check();
        Assert.Equal(MemoryPressure.Moderate, monitor.Level);
        Assert.Equal(400, pool.KeptBytes);

        memory = (90, 2 * Gb);
        monitor.Check();
        Assert.Equal(MemoryPressure.High, monitor.Level);
        Assert.Equal(0, pool.KeptBytes);
        Assert.Equal(400, monitor.FreedBytes);
    }

    [Fact]
    public void Pictures_builds_are_passing_round_stay_while_memory_is_short()
    {
        // Letting them go would only have the next build allocate the same again, leaving gaps in the heap.
        var time = new ManualTime();
        var pool = new BuildBufferPool(1000, time);
        pool.Return(pool.Rent(400));
        using var monitor = Monitor(pool, () => (95, Gb / 2), time);

        monitor.Check();

        Assert.Equal(MemoryPressure.Critical, monitor.Level);
        Assert.Equal(400, pool.KeptBytes);
        time.Advance(MemoryPressureMonitor.KeepWhileBuilding);
        monitor.Check();
        Assert.Equal(0, pool.KeptBytes);
    }

    [Fact]
    public void Trim_with_an_idle_time_keeps_the_pictures_back_more_recently()
    {
        var time = new ManualTime();
        var pool = new BuildBufferPool(1000, time);
        byte[] old = pool.Rent(200), recent = pool.Rent(300);
        pool.Return(old);
        time.Advance(TimeSpan.FromSeconds(20));
        pool.Return(recent);

        Assert.Equal(200, pool.Trim(TimeSpan.FromSeconds(10)));
        Assert.Equal(300, pool.KeptBytes);
        Assert.Same(recent, pool.Rent(300));
    }

    [Fact]
    public void Releases_run_only_when_memory_is_short_and_not_at_every_check()
    {
        var time = new ManualTime();
        (int, long)? memory = (50, 8 * Gb);
        using var monitor = Monitor(new BuildBufferPool(1000, time), () => memory, time);
        int calls = 0;
        monitor.AddRelease(() => { calls++; return 1000; });

        monitor.Check();
        Assert.Equal(0, calls);

        memory = (90, 2 * Gb);
        monitor.Check();
        monitor.Check();
        Assert.Equal(1, calls);
        Assert.Equal(1000, monitor.FreedBytes);

        time.Advance(MemoryPressureMonitor.ReleaseEvery);
        monitor.Check();
        Assert.Equal(2, calls);
    }

    [Fact]
    public void The_heap_is_compacted_when_short_with_gaps_and_not_too_often()
    {
        var time = new ManualTime();
        (int, long)? memory = (90, 2 * Gb);
        long gaps = MemoryPressureMonitor.CompactAboveBytes + 1;
        int compactions = 0;
        using var monitor = new MemoryPressureMonitor(new BuildBufferPool(1000, time), () => memory, time, start: false)
        {
            Fragmented = () => gaps,
            Compact = () => compactions++,
        };

        monitor.Check();
        monitor.Check();
        Assert.Equal(1, compactions);

        time.Advance(MemoryPressureMonitor.CompactEvery);
        gaps = MemoryPressureMonitor.CompactAboveBytes; // small gaps: not worth a pause
        monitor.Check();
        Assert.Equal(1, compactions);

        gaps = 1L << 30;
        memory = (60, 6 * Gb); // plenty of memory: no pause either
        monitor.Check();
        Assert.Equal(1, compactions);
        Assert.Equal(1, monitor.Compactions);
    }

    /// <summary>A monitor checked by hand, whose compaction is only counted (a real one would collect the test host's heap).</summary>
    private static MemoryPressureMonitor Monitor(BuildBufferPool pool, Func<(int, long)?> read, TimeProvider? time = null) =>
        new(pool, read, time, start: false) { Compact = () => { } };

    [Fact]
    public void Pictures_in_use_are_never_taken()
    {
        var pool = new BuildBufferPool(1000);
        byte[] inUse = pool.Rent(300);
        using var monitor = Monitor(pool, () => (97, Gb / 4));

        monitor.Check();

        Assert.Equal(MemoryPressure.Critical, monitor.Level);
        Assert.Equal(300, pool.RentedBytes);
        pool.Return(inUse);
        Assert.Equal(300, pool.KeptBytes); // given back as usual; the next check lets it go
    }

    [Fact]
    public void Trim_lets_every_kept_picture_go()
    {
        var pool = new BuildBufferPool(1000);
        byte[] a = pool.Rent(200), b = pool.Rent(300);
        pool.Return(a);
        pool.Return(b);

        Assert.Equal(500, pool.Trim());
        Assert.Equal(0, pool.KeptBytes);
        Assert.NotSame(a, pool.Rent(200));
    }

    [Fact]
    public void Without_a_reading_nothing_changes()
    {
        var pool = new BuildBufferPool(1000);
        pool.Return(pool.Rent(100));
        using var monitor = new MemoryPressureMonitor(pool, () => null, start: false);

        monitor.Check();

        Assert.Equal(MemoryPressure.Normal, monitor.Level);
        Assert.Equal(100, pool.KeptBytes);
    }
}
