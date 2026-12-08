using OrthoStreamXP.Scenery;
using OrthoStreamXP.Textures;

namespace OrthoStreamXP.Tests;

/// <summary>
/// Texture levels saved on disk stay in RAM only while X-Plane has the texture open; whatever it reads is the same
/// bytes either way. Under memory pressure the builds ahead of X-Plane run fewer at a time.
/// </summary>
public sealed class TextureMemoryTests : IDisposable
{
    private const string Stem = "21904_35824_BI16";
    private readonly TempTree _tree = new();
    private readonly List<IDisposable> _disposables = [];

    public void Dispose()
    {
        foreach (IDisposable item in Enumerable.Reverse(_disposables)) item.Dispose();
        _tree.Dispose();
    }

    /// <summary>1024 px ZL16 textures from zoom 14, a zoom 12 base (level 2), as the streaming tests use.</summary>
    private (TextureStreamer Streamer, SceneryRoots Roots) Streamer()
    {
        var tiles = Track(new TileSource("test", FakeTileServer.Template, 32, handler: new FakeTileServer())
        {
            Store = new TileStore(_tree.PathOf("base"), maxZoom: 12),
        });
        var plan = new TexturePlan(-3, TextureSizing.MaxSize);
        var roots = new SceneryRoots(_tree.PathOf("source"), _tree.PathOf("cache"), null, plan);
        Directory.CreateDirectory(roots.Source);
        var streamer = Track(new TextureStreamer(roots, new TextureBuilder(tiles, 2), new ViewTracker(), new PagingModel(1830),
            new StreamingOptions(NearWaitSeconds: 20, MaxWaitSeconds: 20)));
        return (streamer, roots);
    }

    private T Track<T>(T item) where T : IDisposable
    {
        _disposables.Add(item);
        return item;
    }

    private static VirtualPath Texture => VirtualPath.Of("textures", Stem + ".dds");

    private static byte[] ReadWhole(TextureStreamer streamer, StreamedTexture t)
    {
        byte[] bytes = new byte[t.Layout.Length];
        var cursor = new ReadCursor();
        for (int mip = t.Layout.Levels - 1; mip >= 0; mip--)
            streamer.Read(t, cursor, t.Layout.Offset(mip), bytes.AsSpan((int)t.Layout.Offset(mip), t.Layout.LengthOf(mip)));
        streamer.Read(t, cursor, 0, bytes.AsSpan(0, Dds.HeaderSize));
        return bytes;
    }

    [Fact]
    public async Task A_texture_built_ahead_leaves_ram_once_it_is_on_disk()
    {
        var (streamer, roots) = Streamer();

        Assert.True(await streamer.Warm(Texture, 0, FetchPriority.Background)!);

        Assert.Equal(0, streamer.RamBytes);
        Assert.NotNull(roots.CachedFile(Texture)); // where X-Plane's next open finds it
    }

    [Fact]
    public async Task Levels_read_again_from_disk_are_the_same_bytes()
    {
        var (streamer, roots) = Streamer();
        Assert.True(await streamer.Warm(Texture, 0, FetchPriority.Background)!);
        StreamedTexture t = streamer.Get(Texture)!;

        byte[] served = ReadWhole(streamer, t);

        Assert.Equal(await File.ReadAllBytesAsync(roots.CachedFile(Texture)!, TestContext.Current.CancellationToken), served);
    }

    [Fact]
    public async Task Levels_stay_in_ram_while_x_plane_has_the_texture_open()
    {
        var (streamer, _) = Streamer();
        StreamedTexture t = streamer.Get(Texture)!;
        TextureStreamer.Opened(t);

        Assert.True(await streamer.Warm(Texture, 1, FetchPriority.Background)!);
        Assert.True(streamer.RamBytes > 0);

        streamer.Closed(t);
        Assert.Equal(0, streamer.RamBytes);
    }

    [Fact]
    public async Task The_last_handle_closing_lets_the_levels_go_not_the_first()
    {
        var (streamer, _) = Streamer();
        StreamedTexture t = streamer.Get(Texture)!;
        TextureStreamer.Opened(t);
        TextureStreamer.Opened(t);
        Assert.True(await streamer.Warm(Texture, 1, FetchPriority.Background)!);

        streamer.Closed(t);
        Assert.True(streamer.RamBytes > 0);
        streamer.Closed(t);
        Assert.Equal(0, streamer.RamBytes);
    }

    [Fact]
    public async Task Levels_made_from_the_low_zoom_base_stay_they_are_not_on_disk()
    {
        var (streamer, _) = Streamer();
        StreamedTexture t = streamer.Get(Texture)!;
        TextureStreamer.Opened(t);
        Assert.True(await streamer.Warm(Texture, t.BaseMip, FetchPriority.Background)!);

        streamer.Closed(t);

        Assert.Equal(t.Layout.ChainLength(t.BaseMip), streamer.RamBytes);
    }

    [Fact]
    public async Task When_memory_is_short_levels_from_the_base_go_too_and_come_back_the_same()
    {
        var (streamer, _) = Streamer();
        StreamedTexture t = streamer.Get(Texture)!;
        Assert.True(await streamer.Warm(Texture, t.BaseMip, FetchPriority.Background)!);
        byte[] before = ReadWhole(streamer, t);
        Assert.True(streamer.RamBytes > 0);

        long freed = streamer.ReleaseUnused();

        Assert.True(freed > 0);
        Assert.Equal(0, streamer.RamBytes);
        Assert.Equal(before, ReadWhole(streamer, t)); // made again from the stored tiles, byte for byte
    }

    [Fact]
    public async Task When_memory_is_short_a_texture_x_plane_has_open_keeps_its_levels()
    {
        var (streamer, _) = Streamer();
        StreamedTexture t = streamer.Get(Texture)!;
        TextureStreamer.Opened(t);
        Assert.True(await streamer.Warm(Texture, 1, FetchPriority.Background)!);
        long held = streamer.RamBytes;

        Assert.Equal(0, streamer.ReleaseUnused());
        Assert.Equal(held, streamer.RamBytes);

        streamer.Closed(t);
        Assert.Equal(0, streamer.RamBytes);
    }

    [Fact]
    public async Task A_held_gate_lets_in_no_more_than_its_limit_and_all_again_when_lifted()
    {
        var gate = new WeightedPriorityGate(budget: 100, maxEntries: 8);
        await gate.WaitAsync(1, () => 0);
        gate.LimitEntries(2);

        Task second = gate.WaitAsync(1, () => 0), third = gate.WaitAsync(1, () => 0);
        Assert.True(second.IsCompleted);
        Assert.False(third.IsCompleted);
        Assert.Equal(2, gate.EntryLimit);

        gate.LimitEntries(null);
        await third.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(8, gate.EntryLimit);
    }

    [Fact]
    public void Work_X_Plane_waits_for_is_never_held_by_the_limit()
    {
        var gate = new WeightedPriorityGate(budget: 100, maxEntries: 4);
        gate.LimitEntries(1, heldFrom: FetchPriority.NearWarm);
        Assert.True(gate.WaitAsync(1, () => FetchPriority.Warm).IsCompleted);

        // Held: built ahead, nobody waits for it.
        Assert.False(gate.WaitAsync(1, () => FetchPriority.Warm).IsCompleted);
        // X-Plane waits for these: every place, as without the limit.
        Assert.True(gate.WaitAsync(1, () => FetchPriority.NearRead).IsCompleted);
        Assert.True(gate.WaitAsync(1, () => FetchPriority.ForRead(3)).IsCompleted);
    }

    [Fact]
    public async Task An_ahead_build_a_read_joins_gets_in_at_once()
    {
        var gate = new WeightedPriorityGate(budget: 100, maxEntries: 4);
        gate.LimitEntries(1, heldFrom: FetchPriority.NearWarm);
        await gate.WaitAsync(1, () => FetchPriority.Warm);
        var ticket = new FetchTicket(FetchPriority.Warm);
        Task joined = gate.WaitAsync(1, ticket);
        Assert.False(joined.IsCompleted);

        // X-Plane reads the texture this build is for: the build is raised, and nothing else has to leave first.
        ticket.Raise(FetchPriority.NearRead);
        gate.Recheck();

        await joined.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public void A_limit_never_shuts_the_gate()
    {
        var gate = new WeightedPriorityGate(budget: 100, maxEntries: 8);
        gate.LimitEntries(0);

        Assert.True(gate.WaitAsync(1, () => 0).IsCompleted);
        Assert.Equal(1, gate.EntryLimit);
    }

    [Fact]
    public void Builds_ahead_run_fewer_at_a_time_only_when_memory_is_short()
    {
        Assert.Null(MemoryPressureMonitor.AheadBuildsAt(MemoryPressure.Normal));
        Assert.Null(MemoryPressureMonitor.AheadBuildsAt(MemoryPressure.Moderate));
        Assert.Equal(2, MemoryPressureMonitor.AheadBuildsAt(MemoryPressure.High));
        Assert.Equal(1, MemoryPressureMonitor.AheadBuildsAt(MemoryPressure.Critical));
    }

    [Fact]
    public void The_monitor_says_when_the_level_changes_and_only_then()
    {
        (int, long)? memory = (50, 8L << 30);
        using var monitor = new MemoryPressureMonitor(new BuildBufferPool(1000), () => memory, start: false) { Compact = () => { } };
        var seen = new List<MemoryPressure>();
        monitor.Changed += seen.Add;

        monitor.Check();
        memory = (90, 2L << 30);
        monitor.Check();
        monitor.Check();
        memory = (50, 8L << 30);
        monitor.Check();

        Assert.Equal([MemoryPressure.High, MemoryPressure.Normal], seen);
    }

    [Fact]
    public async Task The_streamer_holds_its_builds_ahead_to_the_limit_given()
    {
        var (streamer, _) = Streamer();
        streamer.HoldAhead(2);
        Assert.Equal(2, streamer.AheadBuildLimit);

        streamer.HoldAhead(null);
        Assert.Equal(TextureStreamer.DefaultMaxBuilds / 2, streamer.AheadBuildLimit);

        // Held to one, builds ahead still all finish, one after another.
        streamer.HoldAhead(1);
        Task<bool>[] builds = [.. Enumerable.Range(0, 3).Select(i =>
            streamer.Warm(VirtualPath.Of("textures", $"{21904 + i * 16}_35824_BI16.dds"), 1, FetchPriority.Background)!)];
        Assert.All(await Task.WhenAll(builds), Assert.True);
    }

    [Fact]
    public void Sharpening_with_the_build_pool_is_the_same_as_without()
    {
        byte[] picture = new byte[300 * 200 * 3];
        new Random(7).NextBytes(picture);
        byte[] pooled = (byte[])picture.Clone();
        var pool = new BuildBufferPool(1 << 20);

        Sharpening.Apply(picture, 300, 200, 4, 1.0);
        Sharpening.Apply(pooled, 300, 200, 4, 1.0, pool);

        Assert.Equal(picture, pooled);
        Assert.Equal(300 * 200, pool.KeptBytes); // the brightness picture came back to the pool
    }
}
