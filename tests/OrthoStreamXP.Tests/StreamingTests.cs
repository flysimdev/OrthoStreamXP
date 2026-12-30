using OrthoStreamXP.Scenery;
using OrthoStreamXP.Setup;
using OrthoStreamXP.Textures;

namespace OrthoStreamXP.Tests;

/// <summary>
/// Mip streaming: X-Plane gets a full-size DDS at once, each read is answered by the levels it touches, and
/// only those levels are downloaded, at the zoom they need.
/// </summary>
public sealed class StreamingTests : IDisposable
{
    /// <summary>A ZL16 texture near 51° N, about 6.2 km across.</summary>
    private const string Stem = "21904_35824_BI16";
    private static readonly (byte R, byte G, byte B) TileColor = (40, 90, 160), FlatColor = (96, 102, 80);

    private readonly TempTree _tree = new();
    private readonly List<IDisposable> _disposables = [];
    private readonly List<TaskCompletionSource> _holds = [];

    public void Dispose()
    {
        foreach (TaskCompletionSource hold in _holds) hold.TrySetResult(); // a failed test leaves no download hanging
        foreach (IDisposable item in Enumerable.Reverse(_disposables)) item.Dispose();
        _tree.Dispose();
    }

    private sealed record Setup(FakeTileServer Server, TileSource Tiles, SceneryRoots Roots, TextureBuilder Builder,
        ViewTracker View, TextureStreamer Streamer);

    /// <param name="level">-3: ZL16 textures are 1024 px from zoom 14, their base level 2 (zoom 12). -2: 2048 px from zoom 15, base level 3.</param>
    /// <remarks>
    /// The engine takes its base zoom from the store; these tests keep a zoom 12 base (not the program's 13), so the small
    /// 1024 px textures still have a near, a middle and a far band apart. The zoom 13 base has tests of its own below.
    /// </remarks>
    private Setup Streaming(int level = -3, double maxWait = 0.2, Func<int, TimeSpan>? delay = null, Setup? sharing = null, int detailedBuilds = 16,
        long buildTiles = TextureStreamer.DefaultBuildTiles, Func<Uri, Task?>? hold = null, Daylight? nightPause = null, ReadLog? readLog = null,
        AltitudeDetail? altitude = null, TextureResolution? resolution = null, ImageryReplacements? replacements = null)
    {
        FakeTileServer server = sharing?.Server ?? new FakeTileServer(delay: delay, hold: hold);
        TileSource tiles = sharing?.Tiles ?? Track(new TileSource("test", FakeTileServer.Template, 32, handler: server) { Store = new TileStore(_tree.PathOf("base"), maxZoom: 12) });
        var plan = new TexturePlan(level, TextureSizing.MaxSize) { Resolution = resolution ?? TextureResolution.Full };
        var roots = new SceneryRoots(_tree.PathOf("source"), _tree.PathOf("cache"), null, plan);
        Directory.CreateDirectory(roots.Source);
        var builder = new TextureBuilder(tiles, 2)
        {
            Replacements = replacements,
            ReplacementBuilder = replacements is null ? null : _ => new TextureBuilder(tiles, 2),
        };
        var view = new ViewTracker();
        // detailedBuilds full-size builds fit in the build memory at once.
        long buildMemory = detailedBuilds * TextureStreamer.BuildWeight(plan.SizeFor(16));
        // k = 1830: the distances in these tests are laid out for it, whatever the default.
        var streamer = Track(new TextureStreamer(roots, builder, view, new PagingModel(1830),
            new StreamingOptions(NearWaitSeconds: 20, MaxWaitSeconds: maxWait, BuildMemoryBytes: buildMemory, BuildTiles: buildTiles), nightPause,
            readLog, "Test package", altitude));
        return new Setup(server, tiles, roots, builder, view, streamer);
    }

    private T Track<T>(T item) where T : IDisposable
    {
        _disposables.Add(item);
        return item;
    }

    private static VirtualPath Texture(string stem = Stem) => VirtualPath.Of("textures", stem + ".dds");

    private static int[] Zooms(FakeTileServer server) =>
        [.. server.Requests.Select(u => int.Parse(u.Segments[1].TrimEnd('/'), System.Globalization.CultureInfo.InvariantCulture))];

    /// <summary>The column of the ZL16 texture a tile belongs to (35824 for <see cref="Stem"/>), at zoom 16 or coarser.</summary>
    private static int ColumnOf(Uri tile)
    {
        int zoom = int.Parse(tile.Segments[1].TrimEnd('/'), System.Globalization.CultureInfo.InvariantCulture);
        int x = int.Parse(tile.Segments[2].TrimEnd('/'), System.Globalization.CultureInfo.InvariantCulture);
        return (x << (16 - zoom)) & ~15;
    }

    /// <summary>The row of the ZL16 texture a tile belongs to (21904 for <see cref="Stem"/>), at zoom 16 or coarser.</summary>
    private static int RowOf(Uri tile)
    {
        int zoom = int.Parse(tile.Segments[1].TrimEnd('/'), System.Globalization.CultureInfo.InvariantCulture);
        int y = int.Parse(tile.Segments[3].TrimEnd('/'), System.Globalization.CultureInfo.InvariantCulture);
        return (y << (16 - zoom)) & ~15;
    }

    /// <summary>Whether a tile of the texture in that column was asked for at that zoom.</summary>
    private static bool Requested(Setup s, int column, int zoom) =>
        s.Server.Requests.Any(u => ColumnOf(u) == column && int.Parse(u.Segments[1].TrimEnd('/'), System.Globalization.CultureInfo.InvariantCulture) == zoom);

    /// <summary>A download hold the test releases; released anyway when the test ends.</summary>
    private TaskCompletionSource Hold()
    {
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _holds.Add(hold);
        return hold;
    }

    private static async Task Until(Func<bool> condition, double seconds = 20)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out waiting");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Reads one whole level the way X-Plane does: from its first byte to its last.</summary>
    private static (byte[] Bytes, ReadAnswer Answer) ReadLevel(TextureStreamer streamer, StreamedTexture t, int mip, ReadCursor? cursor = null)
    {
        byte[] bytes = new byte[t.Layout.LengthOf(mip)];
        ReadAnswer answer = streamer.Read(t, cursor ?? new ReadCursor(), t.Layout.Offset(mip), bytes);
        return (bytes, answer);
    }

    private static void AssertColor((byte R, byte G, byte B) expected, byte[] level, int size)
    {
        byte[] rgb = Dds.DecodeLevel(level, size, size);
        Assert.InRange(rgb[0], expected.R - 8, expected.R + 8);
        Assert.InRange(rgb[1], expected.G - 8, expected.G + 8);
        Assert.InRange(rgb[2], expected.B - 8, expected.B + 8);
    }

    // ---------------------------------------------------------------- the file

    [Fact]
    public void The_layout_matches_a_whole_encoded_dds_level_by_level()
    {
        byte[] rgb = new byte[64 * 64 * 3];
        new Random(1).NextBytes(rgb);
        byte[] dds = Dds.Encode(rgb, 64, 64, workers: 1, out _, out _);
        DdsLayout layout = DdsLayout.For(64);

        Assert.Equal(7, layout.Levels);
        Assert.Equal(dds.Length, layout.Length);
        Assert.Equal(dds[..Dds.HeaderSize], layout.Header.ToArray());
        Assert.Equal(dds[Dds.HeaderSize..], Dds.EncodeChain(rgb, layout, 0, workers: 1));
        Assert.Equal(dds[(int)layout.Offset(3)..], Dds.EncodeChain(MipFilter.Half(MipFilter.Half(MipFilter.Half(rgb, 64, 64, 1), 32, 32, 1), 16, 16, 1), layout, 3, 1));
        Assert.Equal(0, layout.MipAt(Dds.HeaderSize));
        Assert.Equal(0, layout.MipAt(layout.Offset(1) - 1));
        Assert.Equal(1, layout.MipAt(layout.Offset(1)));
        Assert.Equal(6, layout.MipAt(layout.Length - 1));
    }

    [Fact]
    public void Chains_encoded_one_after_another_match_a_whole_dds_although_they_share_pooled_pictures()
    {
        DdsLayout layout = DdsLayout.For(256);
        foreach (int seed in new[] { 1, 2, 3 }) // the second and third get the pooled pictures the one before left dirty
        {
            byte[] rgb = new byte[256 * 256 * 3];
            new Random(seed).NextBytes(rgb);
            byte[] dds = Dds.Encode(rgb, 256, 256, workers: 1, out _, out _);
            Assert.Equal(dds[Dds.HeaderSize..], Dds.EncodeChain(rgb, layout, 0, workers: 2));
        }
    }

    [Fact]
    public void Box_halving_into_a_longer_pooled_array_writes_the_same_pixels()
    {
        byte[] rgb = new byte[32 * 32 * 3];
        new Random(4).NextBytes(rgb);
        byte[] longer = new byte[16 * 16 * 3 + 100];
        Array.Fill(longer, (byte)7);

        Images.BoxHalfInto(rgb, 32, 32, longer, 1);

        Assert.Equal(Images.BoxHalf(rgb, 32, 32, 1), longer[..(16 * 16 * 3)]);
        Assert.Throws<ArgumentException>(() => Images.BoxHalfInto(rgb, 32, 32, new byte[16 * 16 * 3 - 1], 1));
    }

    [Fact]
    public void A_flat_level_is_one_opaque_colour()
    {
        byte[] level = Dds.FlatLevel(16, 96, 102, 80);
        Assert.Equal(Dds.LevelLength(16), level.Length);
        AssertColor(FlatColor, level, 16);
    }

    [Fact]
    public void The_top_rows_of_a_stretched_level_are_the_whole_levels_first_bytes()
    {
        byte[] rgb = new byte[64 * 64 * 3];
        new Random(2).NextBytes(rgb);
        byte[] whole = Images.ResizeBicubic(rgb, 64, 64, 1024, 1024, workers: 2);

        byte[] top = Images.ResizeBicubicTop(rgb, 64, 64, 1024, 1024, rows: 32, workers: 2);
        Assert.Equal(1024 * 32 * 3, top.Length);
        Assert.Equal(whole[..top.Length], top);
        Assert.Equal(Dds.EncodeLevel(whole, 1024, workers: 2)[..(256 * 8 * 8)], Dds.EncodeRows(top, 1024, 32, workers: 2)); // 8 rows of 256 blocks
        Assert.Equal(Dds.FlatLevel(1024, 96, 102, 80)[..1000], Dds.FlatBlocks(1000, 96, 102, 80)[..1000]);
    }

    [Fact]
    public void Every_read_gets_the_header_and_its_full_length()
    {
        Setup s = Streaming();
        StreamedTexture t = s.Streamer.Get(Texture())!;
        Assert.Equal(1024, t.Layout.Size);

        byte[] header = new byte[Dds.HeaderSize];
        Assert.Equal(Dds.HeaderSize, s.Streamer.Read(t, new ReadCursor(), 0, header).Bytes);
        Assert.Equal(t.Layout.Header.ToArray(), header);

        // A read past the last level ends at the end of the file; one beyond it reads nothing.
        byte[] tail = new byte[4096];
        long lastLevel = t.Layout.Offset(t.Layout.Levels - 1);
        Assert.Equal((int)(t.Layout.Length - lastLevel), s.Streamer.Read(t, new ReadCursor(), lastLevel, tail).Bytes);
        Assert.Equal(0, s.Streamer.Read(t, new ReadCursor(), t.Layout.Length, tail).Bytes);
    }

    [Fact]
    public void Each_level_is_fetched_at_the_zoom_it_needs()
    {
        var plan = new TexturePlan(0, TextureSizing.MaxSize); // Ultra: ZL16 textures 8192 px from zoom 17
        var zl16 = new StreamedTexture(Texture(), TextureName.TryParseFile(Stem + ".dds", out var name) ? name : default, plan, 12);
        Assert.Equal(8192, zl16.Layout.Size);
        Assert.Equal([17, 16, 15, 14, 13, 12], Enumerable.Range(0, 6).Select(zl16.ZoomFor));
        Assert.Equal(5, zl16.BaseMip); // level 5 of an 8192 px ZL16 texture is one ZL12 tile

        var coarse = new StreamedTexture(Texture(), name, new TexturePlan(-2, TextureSizing.MaxSize), 12);
        Assert.Equal((2048, 15, 3), (coarse.Layout.Size, coarse.ZoomFor(0), coarse.BaseMip));
    }

    [Fact]
    public void The_programs_zoom_13_base_is_one_level_sharper()
    {
        TextureName name = TextureName.TryParseFile(Stem + ".dds", out var parsed) ? parsed : default;
        // Extra and Ultra: 8192 px from zoom 17, the base level 4 (four ZL13 tiles, 512 px) instead of 5.
        var extra = new StreamedTexture(Texture(), name, new TexturePlan(1), TileStore.DefaultMaxZoom);
        Assert.Equal((8192, 13, 4), (extra.Layout.Size, extra.ZoomFor(4), extra.BaseMip));
        // Balanced: 2048 px from zoom 15, the base level 2 (512 px), past the near band: a far read, answered at once.
        var balanced = new StreamedTexture(Texture(), name, new TexturePlan(-2), TileStore.DefaultMaxZoom);
        Assert.Equal((2048, 13, 2), (balanced.Layout.Size, balanced.ZoomFor(2), balanced.BaseMip));
        Assert.Equal(Band.Far, TextureStreamer.BandOf(balanced, balanced.BaseMip));
    }

    // ---------------------------------------------------------------- reads

    /// <summary>A position far from <paramref name="t"/> while flying: the start is over, and its reads are far.</summary>
    private static void Flying(Setup s, StreamedTexture t) =>
        s.View.Update(new CameraReport(t.Lat - 3, t.Lon, 300, null, new Motion(60, 0), false, DateTime.UtcNow));

    [Fact]
    public async Task In_flight_a_far_read_is_answered_at_once_and_its_one_base_tile_is_fetched_behind_it()
    {
        Setup s = Streaming();
        StreamedTexture t = s.Streamer.Get(Texture())!;
        Flying(s, t);

        var (first, answer) = ReadLevel(s.Streamer, t, t.BaseMip);
        Assert.Equal((Band.Far, Served.Flat), (answer.Band, answer.Served)); // nothing of the place at hand yet
        Assert.Equal(t.Layout.LengthOf(t.BaseMip), answer.Bytes);
        AssertColor(FlatColor, first, t.Layout.SizeOf(t.BaseMip));

        await Until(() => s.Streamer.RealFrom(t) <= t.BaseMip);
        var (second, again) = ReadLevel(s.Streamer, t, t.BaseMip);
        Assert.Equal(Served.Real, again.Served);
        AssertColor(TileColor, second, t.Layout.SizeOf(t.BaseMip));
        Assert.Equal([12], Zooms(s.Server)); // one ZL12 tile, kept in the low-zoom base
        Assert.True(s.Tiles.Store!.Contains(35824 >> 4, 21904 >> 4, 12));
    }

    [Fact]
    public void At_a_start_a_far_read_with_nothing_at_hand_waits_for_its_base_tile_instead_of_a_flat_colour()
    {
        // The first start with a new cache, 17 Nov: X-Plane loaded the whole area before the base tiles were in,
        // 1007 far reads got one flat colour, and it read only a third of those textures again.
        Setup s = Streaming(delay: z => z == 12 ? TimeSpan.FromSeconds(1.5) : TimeSpan.Zero);
        StreamedTexture t = s.Streamer.Get(Texture())!;
        Assert.True(s.View.Starting); // no position yet

        var (bytes, answer) = ReadLevel(s.Streamer, t, t.BaseMip);

        Assert.Equal((Band.Far, Served.Real), (answer.Band, answer.Served));
        Assert.True(answer.WaitMs > 1000, $"waited {answer.WaitMs} ms for the 1.5 s base tile");
        AssertColor(TileColor, bytes, t.Layout.SizeOf(t.BaseMip));
        StreamingFacts facts = s.Streamer.Facts();
        Assert.Equal((0L, 0L), (facts.StartWaits, facts.FlightWaits)); // not the tuning's near and middle waits
    }

    [Fact]
    public void At_a_start_a_far_read_with_a_coarser_tile_at_hand_gets_a_stand_in_at_once()
    {
        Setup s = Streaming(delay: z => z == 12 ? TimeSpan.FromSeconds(1.5) : TimeSpan.Zero);
        StreamedTexture t = s.Streamer.Get(Texture())!;
        s.Tiles.Store!.Save(35824 >> 5, 21904 >> 5, 11, FakeTileServer.Tile); // the zoom 11 tile around it, from an earlier flight
        Assert.True(s.View.Starting);

        var (bytes, answer) = ReadLevel(s.Streamer, t, t.BaseMip);

        Assert.Equal((Band.Far, Served.StandIn), (answer.Band, answer.Served)); // the right picture, only blurrier
        Assert.Equal(0, answer.WaitMs);
        AssertColor(TileColor, bytes, t.Layout.SizeOf(t.BaseMip));
    }

    [Fact]
    public void A_near_read_waits_for_full_detail_and_the_whole_texture_is_cached()
    {
        Setup s = Streaming();
        StreamedTexture t = s.Streamer.Get(Texture())!;

        var (bytes, answer) = ReadLevel(s.Streamer, t, 0);
        Assert.Equal((Band.Near, Served.Real), (answer.Band, answer.Served));
        AssertColor(TileColor, bytes, 1024);
        Assert.Equal(16, Zooms(s.Server).Count(z => z == 14)); // 4 x 4 tiles at zoom 14, nothing else
        Assert.All(Zooms(s.Server), z => Assert.Equal(14, z));

        string cached = s.Roots.CachedFile(Texture())!;
        Assert.Equal(bytes, File.ReadAllBytes(cached).AsSpan((int)t.Layout.Offset(0), bytes.Length).ToArray());
    }

    [Fact]
    public void At_medium_resolution_a_halved_texture_streams_from_the_same_tiles()
    {
        Setup s = Streaming(resolution: TextureResolution.Medium);
        StreamedTexture t = s.Streamer.Get(Texture())!;
        Assert.Equal(512, t.Layout.Size); // 1024 px at full resolution, halved in the ZL16 areas
        Assert.Equal([14, 12], Enumerable.Range(0, 2).Select(t.ZoomFor)); // level 1 (256 px) is one zoom 12 tile

        var (bytes, answer) = ReadLevel(s.Streamer, t, 0);
        Assert.Equal((Band.Near, Served.Real), (answer.Band, answer.Served));
        AssertColor(TileColor, bytes, 512);
        Assert.All(Zooms(s.Server), z => Assert.Equal(14, z)); // the same 4 x 4 tiles at zoom 14 as Full's

        byte[] cached = File.ReadAllBytes(s.Roots.CachedFile(Texture())!);
        Assert.Equal(t.Layout.Length, cached.Length);
        Assert.Equal<(int, int)?>((512, 512), Dds.ReadDimensions(s.Roots.CachedFile(Texture())!));
    }

    [Fact]
    public void A_read_of_level_1_downloads_only_level_1s_zoom_and_keeps_the_chain()
    {
        Setup s = Streaming();
        StreamedTexture t = s.Streamer.Get(Texture())!;

        var (_, answer) = ReadLevel(s.Streamer, t, 1);
        Assert.Equal((Band.Near, Served.Real), (answer.Band, answer.Served));
        Assert.Equal([13, 13, 13, 13], Zooms(s.Server)); // 2 x 2 tiles at zoom 13 instead of 16 at zoom 14
        Assert.True(File.Exists(_tree.PathOf("cache/.xpstream/mips/5476_8956_PX14.mip1"))); // named for zoom 14, where it is downloaded
        Assert.Null(s.Roots.CachedFile(Texture())); // level 0 was never read, so never fetched
    }

    [Fact]
    public async Task A_middle_read_that_times_out_gets_a_stand_in_from_the_base_then_the_real_level()
    {
        Setup s = Streaming(level: -2, maxWait: 0.2, delay: z => z == 13 ? TimeSpan.FromSeconds(1.5) : TimeSpan.Zero);
        StreamedTexture t = s.Streamer.Get(Texture())!;
        Assert.Equal(3, t.BaseMip);
        ReadLevel(s.Streamer, t, 3);
        await Until(() => s.Streamer.RealFrom(t) <= 3); // the base tile is in
        s.View.Update(new CameraReport(t.Lat - 3, t.Lon, 300, null, new Motion(60, 0), false, DateTime.UtcNow)); // flying: max-wait

        var (standIn, answer) = ReadLevel(s.Streamer, t, 2);
        Assert.Equal((Band.Middle, Served.StandIn), (answer.Band, answer.Served));
        Assert.InRange(answer.WaitMs, 150, 1400);
        AssertColor(TileColor, standIn, 512); // stretched from the base: the right picture, only blurrier

        await Until(() => s.Streamer.RealFrom(t) <= 2);
        Assert.Equal(Served.Real, ReadLevel(s.Streamer, t, 2).Answer.Served);
        Assert.Equal(4, Zooms(s.Server).Count(z => z == 13));
    }

    [Fact]
    public async Task At_a_start_a_middle_read_waits_near_wait_for_the_real_level()
    {
        // The Extra start of 3 Nov: parked on the loading screen, middle reads got stand-ins after max-wait, and
        // X-Plane read none of them again until the aircraft moved.
        Setup s = Streaming(level: -2, maxWait: 0.2, delay: z => z == 13 ? TimeSpan.FromSeconds(1.5) : TimeSpan.Zero);
        StreamedTexture t = s.Streamer.Get(Texture())!;
        ReadLevel(s.Streamer, t, 3);
        await Until(() => s.Streamer.RealFrom(t) <= 3);
        Assert.True(s.View.Starting); // no position yet

        var (_, answer) = ReadLevel(s.Streamer, t, 2);

        Assert.Equal((Band.Middle, Served.Real), (answer.Band, answer.Served));
        Assert.True(answer.WaitMs > 1000, $"waited {answer.WaitMs} ms, past max-wait for the 1.5 s picture");
        StreamingFacts facts = s.Streamer.Facts();
        Assert.Equal((0, 0L), (facts.StartTimedOut, facts.FlightWaits)); // a start wait, not a flight one
    }

    [Fact]
    public async Task Real_levels_are_found_again_after_a_restart_without_downloads()
    {
        Setup first = Streaming(level: -2);
        StreamedTexture t = first.Streamer.Get(Texture())!;
        ReadLevel(first.Streamer, t, 2); // middle: fetched at zoom 13 and saved
        await Until(() => first.Streamer.RealFrom(t) <= 2);
        int downloads = first.Server.Requests.Count;

        Setup second = Streaming(level: -2, sharing: first);
        StreamedTexture again = second.Streamer.Get(Texture())!;
        Assert.Equal(2, second.Streamer.RealFrom(again));
        var (bytes, answer) = ReadLevel(second.Streamer, again, 2);
        Assert.Equal(Served.Real, answer.Served);
        AssertColor(TileColor, bytes, 512);
        Assert.Equal(downloads, first.Server.Requests.Count);
    }

    [Fact]
    public async Task A_level_read_in_pieces_stays_one_version_when_better_data_arrives_in_between()
    {
        Setup s = Streaming();
        StreamedTexture t = s.Streamer.Get(Texture())!;
        int mip = t.BaseMip, half = t.Layout.LengthOf(mip) / 2;
        var cursor = new ReadCursor();
        byte[] firstHalf = new byte[half], secondHalf = new byte[half];
        Flying(s, t); // at a start the first half would wait for the base tile

        s.Streamer.Read(t, cursor, t.Layout.Offset(mip), firstHalf); // flat: nothing at hand
        await Until(() => s.Streamer.RealFrom(t) <= mip);
        s.Streamer.Read(t, cursor, t.Layout.Offset(mip) + half, secondHalf);
        Assert.Equal(Dds.FlatLevel(t.Layout.SizeOf(mip), 96, 102, 80)[half..(2 * half)], secondHalf);

        // The next load (a new handle) gets the real level.
        Assert.Equal(Served.Real, ReadLevel(s.Streamer, t, mip).Answer.Served);
    }

    [Fact]
    public void A_buffered_read_that_takes_a_little_of_the_finer_level_waits_only_for_the_one_it_is_after()
    {
        Setup s = Streaming();
        StreamedTexture t = s.Streamer.Get(Texture())!;
        long start = t.Layout.Offset(t.BaseMip) - 64; // the last 64 bytes of level 1, then the base levels
        byte[] bytes = new byte[t.Layout.Length - start];

        ReadAnswer answer = s.Streamer.Read(t, new ReadCursor(), start, bytes);
        Assert.Equal(Band.Far, answer.Band); // not near, as level 1 alone would be
        Assert.Equal(bytes.Length, answer.Bytes);
        Assert.DoesNotContain(13, Zooms(s.Server)); // level 1's zoom is never fetched for it
    }

    [Fact]
    public void The_camera_can_make_a_read_nearer_but_never_farther()
    {
        Setup s = Streaming();
        StreamedTexture t = s.Streamer.Get(Texture())!;
        Assert.Equal(Band.Far, s.Streamer.Classify(t, 5).Band); // no camera: the level read decides

        s.View.Update(new CameraReport(t.Lat, t.Lon, 2, null, null, false, DateTime.UtcNow));
        Assert.Equal(Band.Near, s.Streamer.Classify(t, 5).Band); // right above it

        s.View.Update(new CameraReport(t.Lat + 1, t.Lon, 2, null, null, false, DateTime.UtcNow));
        Assert.Equal(Band.Near, s.Streamer.Classify(t, 0).Band); // 110 km away, but X-Plane wants full detail
        Assert.Equal(Band.Far, s.Streamer.Classify(t, 5).Band);

        s.View.Update(new CameraReport(t.Lat, t.Lon, 2, null, null, false, DateTime.UtcNow - TimeSpan.FromMinutes(1)));
        Assert.Equal((Band.Far, (double?)null), s.Streamer.Classify(t, 5)); // an old position is not trusted
    }

    // ---------------------------------------------------------------- X-Plane's read pattern (from a real session)

    [Fact]
    public void Level_0_read_on_from_the_header_chunk_waits_for_full_detail_and_stays_real()
    {
        Setup s = Streaming();
        StreamedTexture t = s.Streamer.Get(Texture())!;
        var cursor = new ReadCursor();

        // X-Plane always reads the first 64 KB first: the header and the start of level 0. That waits for nothing.
        ReadAnswer header = s.Streamer.Read(t, cursor, 0, new byte[ReadPattern.HeaderChunk]);
        Assert.Equal((null, null), (header.Wanted, header.Band));
        Assert.Empty(s.Server.Requests);

        // Reading on from there means it wants level 0: that read waits for it, and the rest of level 0 is real too.
        ReadAnswer next = s.Streamer.Read(t, cursor, ReadPattern.HeaderChunk, new byte[65536]);
        Assert.Equal((0, Band.Near, Served.Real), (next.Wanted, next.Band, next.Served));
        Assert.All(Zooms(s.Server), z => Assert.Equal(14, z));
        long rest = t.Layout.Offset(1) - 2 * ReadPattern.HeaderChunk;
        byte[] tail = new byte[rest];
        ReadAnswer more = s.Streamer.Read(t, cursor, 2 * ReadPattern.HeaderChunk, tail);
        Assert.Equal(Served.Real, more.Served);
        AssertColor(TileColor, tail[^8..], 4); // the last block of level 0
        Assert.Equal(2, s.Streamer.Reads); // the header chunk is not a read of a level
    }

    [Fact]
    public async Task The_header_chunk_gets_the_first_rows_of_level_0s_stand_in_without_making_the_whole_level()
    {
        Setup s = Streaming(); // 1024 px: the header chunk holds the first 32 of level 0's rows
        StreamedTexture t = s.Streamer.Get(Texture())!;
        byte[] chunk = new byte[ReadPattern.HeaderChunk];
        int levelBytes = chunk.Length - Dds.HeaderSize;

        Assert.Equal(Served.Flat, s.Streamer.Read(t, new ReadCursor(), 0, chunk).Served); // nothing of the place at hand
        Assert.Equal(Dds.FlatLevel(1024, 96, 102, 80)[..levelBytes], chunk[Dds.HeaderSize..]);

        ReadLevel(s.Streamer, t, t.BaseMip);
        await Until(() => s.Streamer.RealFrom(t) <= t.BaseMip);
        Assert.Equal(Served.StandIn, s.Streamer.Read(t, new ReadCursor(), 0, chunk).Served);
        int baseSize = t.Layout.SizeOf(t.BaseMip);
        byte[] baseRgb = Dds.DecodeLevel(ReadLevel(s.Streamer, t, t.BaseMip).Bytes, baseSize, baseSize);
        byte[] wholeStandIn = Dds.EncodeLevel(s.Builder.ResizeTo(baseRgb, baseSize, 1024), 1024, workers: 1);
        Assert.Equal(wholeStandIn[..levelBytes], chunk[Dds.HeaderSize..]); // what the whole stand-in has there
        lock (t.Gate) Assert.False(t.StandIns.ContainsKey(0)); // made for those rows only, and not kept
    }

    [Fact]
    public void Level_1_read_after_the_header_chunk_downloads_only_level_1()
    {
        Setup s = Streaming(); // 1024 px: level 1 is zoom 13, 4 tiles; full detail would be 16 at zoom 14
        StreamedTexture t = s.Streamer.Get(Texture())!;
        var cursor = new ReadCursor();
        s.Streamer.Read(t, cursor, 0, new byte[ReadPattern.HeaderChunk]);

        long chunk = t.Layout.Offset(1) / 65536 * 65536; // X-Plane's 64 KB chunk holding level 1's start
        ReadAnswer answer = s.Streamer.Read(t, cursor, chunk, new byte[65536]);
        Assert.Equal((1, Band.Near, Served.Real), (answer.Wanted, answer.Band, answer.Served));
        Assert.Equal([13, 13, 13, 13], Zooms(s.Server));
        Assert.Null(s.Roots.CachedFile(Texture()));
    }

    [Fact]
    public void A_distance_from_the_estimated_position_is_not_logged_as_a_measurement()
    {
        Setup s = Streaming();
        StreamedTexture t = s.Streamer.Get(Texture())!;
        var (_, answer) = ReadLevel(s.Streamer, t, 0); // full detail: places the aircraft here
        Assert.True(s.View.Current!.Inferred);
        Assert.Null(answer.DistanceM);
    }

    [Fact]
    public async Task The_tail_read_of_the_loading_screen_asks_only_for_the_levels_after_its_first_bytes()
    {
        Setup s = Streaming(level: -2); // 2048 px, base level 3
        StreamedTexture t = s.Streamer.Get(Texture())!;
        var cursor = new ReadCursor();
        s.Streamer.Read(t, cursor, 0, new byte[ReadPattern.HeaderChunk]);

        // X-Plane's 64 KB buffering starts the read 20 KB inside level 2, but it is after level 3 and smaller.
        const int length = 64312;
        ReadAnswer answer = s.Streamer.Read(t, cursor, t.Layout.Length - length, new byte[length]);
        Assert.Equal((3, Band.Far), (answer.Wanted, answer.Band));
        await Until(() => s.Streamer.RealFrom(t) <= 3);
        Assert.Equal([12], Zooms(s.Server)); // one base tile, not level 2's 16 tiles at zoom 14
    }

    // ---------------------------------------------------------------- photos skipped at night

    [Fact]
    public async Task At_night_a_near_read_downloads_only_the_base_tile_and_is_not_counted_as_a_blurry_read()
    {
        var sun = new Daylight();
        sun.Offer(-20);
        Setup s = Streaming(maxWait: 5, nightPause: sun);
        StreamedTexture t = s.Streamer.Get(Texture())!;

        var (bytes, answer) = ReadLevel(s.Streamer, t, 0);
        Assert.True(s.Streamer.PhotosPaused);
        Assert.Equal((Band.Near, Served.StandIn), (answer.Band, answer.Served)); // the base, stretched
        AssertColor(TileColor, bytes, 1024);
        Assert.Equal([12], Zooms(s.Server));
        Assert.Null(s.Roots.CachedFile(Texture()));
        // Blurry by choice: not a read the tuning, the flight report or the Home page counts against the photos.
        Assert.Equal((0L, 0L, 1L), (s.Streamer.Reads, s.Streamer.StandInReads, s.Streamer.NightReads));

        await Until(() => s.Streamer.RealFrom(t) == t.BaseMip);
        Assert.Equal([12], Zooms(s.Server));
    }

    [Fact]
    public async Task The_builds_log_records_each_streamed_build_with_what_it_downloaded()
    {
        string builds;
        using (ReadLog log = ReadLog.Start(_tree.PathOf("logs")))
        {
            Setup s = Streaming(maxWait: 5, readLog: log);
            StreamedTexture t = s.Streamer.Get(Texture())!;
            s.View.Update(new CameraReport(t.Lat, t.Lon, 3000, 200, null, false, DateTime.UtcNow)); // 3 km above its centre
            ReadLevel(s.Streamer, t, 0);
            await Until(() => s.Streamer.RealFrom(t) == 0); // logged before it is real; disposing the log writes the line
            builds = log.BuildsPath;
        }
        string[] lines = File.ReadAllLines(builds);
        Assert.Equal("time_s,package,path,from_mip,size_px,zoom,reason,distance_m,size_m,tiles_downloaded,bytes_downloaded,tiles_reused,seconds,outcome", lines[0]);
        string[] full = lines.Skip(1).Select(l => l.Split(',')).Single(f => f[3] == "0");
        Assert.Equal(["Test package", "textures/" + Stem + ".dds", "0", "1024", "14", "read"], full[1..7]);
        Assert.Equal("3000", full[7]); // the camera's distance, its height included
        Assert.Equal("16", full[9]); // 1024 px: 4 x 4 tiles at zoom 14 (16 + level change -3 + 1)
        Assert.True(long.Parse(full[10], System.Globalization.CultureInfo.InvariantCulture) > 0);
        Assert.Equal("ok", full[13]);
    }

    // ---------------------------------------------------------------- Dynamic quality

    /// <summary>A step half the test textures' size (512 of 1024 px): held to it, level 1 is the finest fetched.</summary>
    private static AltitudeDetail HalfSizeHigh() => new([new DetailTier("Half", 1000, new TexturePlan(-3, 512))], "Full");

    private static CameraReport Above(StreamedTexture t, double heightM) => new(t.Lat, t.Lon, heightM, null, null, false, DateTime.UtcNow);

    [Fact]
    public void High_up_with_Dynamic_quality_a_near_read_downloads_only_the_steps_level_and_is_not_counted_as_blurry()
    {
        AltitudeDetail altitude = HalfSizeHigh();
        Setup s = Streaming(maxWait: 5, altitude: altitude);
        StreamedTexture t = s.Streamer.Get(Texture())!;
        altitude.Offer(Above(t, 2000)); // 6,600 ft: above the step
        s.View.Update(Above(t, 2000));
        Assert.Equal((1, HeldBack.Altitude), s.Streamer.Finest(t));

        var (bytes, answer) = ReadLevel(s.Streamer, t, 0);

        Assert.Equal(Served.StandIn, answer.Served); // level 1, stretched
        AssertColor(TileColor, bytes, 1024);
        Assert.Equal(1, s.Streamer.RealFrom(t));
        Assert.DoesNotContain(14, Zooms(s.Server)); // level 0's zoom never asked for
        Assert.Contains(13, Zooms(s.Server));
        Assert.Null(s.Roots.CachedFile(Texture()));
        // Blurry by choice: not a read the tuning, the flight report or the Home page counts against the photos.
        Assert.Equal((0L, 0L, 1L, 0L), (s.Streamer.Reads, s.Streamer.StandInReads, s.Streamer.AltitudeReads, s.Streamer.NightReads));
    }

    [Fact]
    public async Task Load_ahead_stops_at_the_steps_level_high_up_and_fetches_full_detail_once_the_step_is_left()
    {
        AltitudeDetail altitude = HalfSizeHigh();
        Setup s = Streaming(altitude: altitude);
        StreamedTexture t = s.Streamer.Get(Texture())!;
        altitude.Offer(Above(t, 2000));

        Assert.True(await s.Streamer.Warm(Texture(), 0, FetchPriority.Background)!);
        Assert.Equal(1, s.Streamer.RealFrom(t));
        Assert.DoesNotContain(14, Zooms(s.Server));
        Assert.True(await s.Streamer.Warm(Texture(), 0, FetchPriority.Background)!); // has all it may fetch: nothing more
        Assert.DoesNotContain(14, Zooms(s.Server));

        altitude.Offer(Above(t, 100)); // 330 ft: below the step and its margin
        Assert.Equal((0, HeldBack.No), s.Streamer.Finest(t));
        Assert.True(await s.Streamer.Warm(Texture(), 0, FetchPriority.Background)!);
        Assert.Equal(0, s.Streamer.RealFrom(t));
        Assert.Contains(14, Zooms(s.Server));
    }

    [Fact]
    public void A_held_back_level_read_around_an_interleaved_tail_read_is_counted_held_back_in_every_piece()
    {
        // A step a quarter of the size: level 2 (the base) is the finest fetched, so level 1 is held back.
        var altitude = new AltitudeDetail([new DetailTier("Quarter", 1000, new TexturePlan(-3, 256))], "Full");
        Setup s = Streaming(maxWait: 5, altitude: altitude);
        StreamedTexture t = s.Streamer.Get(Texture())!;
        altitude.Offer(Above(t, 2000));
        s.View.Update(Above(t, 2000));
        var cursor = new ReadCursor();
        int half = t.Layout.LengthOf(1) / 2;

        // As X-Plane did on the flight: half of level 1, the tail from level 3, then the rest of level 1.
        Assert.Equal(Served.StandIn, s.Streamer.Read(t, cursor, t.Layout.Offset(1), new byte[half]).Served);
        Assert.Equal(Served.Real, s.Streamer.Read(t, cursor, t.Layout.Offset(3), new byte[t.Layout.Length - t.Layout.Offset(3)]).Served);
        Assert.Equal(Served.StandIn, s.Streamer.Read(t, cursor, t.Layout.Offset(1) + half, new byte[t.Layout.LengthOf(1) - half]).Served);

        Assert.Equal((2L, 0L), (s.Streamer.AltitudeReads, s.Streamer.StandInReads));
    }

    [Fact]
    public void Night_takes_precedence_over_Dynamic_quality()
    {
        var sun = new Daylight();
        sun.Offer(-20);
        AltitudeDetail altitude = HalfSizeHigh();
        Setup s = Streaming(nightPause: sun, altitude: altitude);
        StreamedTexture t = s.Streamer.Get(Texture())!;
        altitude.Offer(Above(t, 2000));
        Assert.Equal((t.BaseMip, HeldBack.Night), s.Streamer.Finest(t));
    }

    [Fact]
    public async Task At_night_every_piece_of_a_level_read_in_pieces_counts_as_a_night_read()
    {
        var sun = new Daylight();
        sun.Offer(-20);
        Setup s = Streaming(maxWait: 5, nightPause: sun);
        StreamedTexture t = s.Streamer.Get(Texture())!;
        ReadLevel(s.Streamer, t, t.BaseMip); // the base, so the night reads below are stretched from it
        await Until(() => s.Streamer.RealFrom(t) == t.BaseMip);
        (long reads, long standIns) = (s.Streamer.Reads, s.Streamer.StandInReads); // the base's own read, flat before it arrived

        var cursor = new ReadCursor();
        long start = t.Layout.Offset(1);
        int half = t.Layout.LengthOf(1) / 2;
        Assert.Equal(Served.StandIn, s.Streamer.Read(t, cursor, start, new byte[half]).Served);
        Assert.Equal(Served.StandIn, s.Streamer.Read(t, cursor, start + half, new byte[t.Layout.LengthOf(1) - half]).Served);

        Assert.Equal((reads, standIns, 2L), (s.Streamer.Reads, s.Streamer.StandInReads, s.Streamer.NightReads));
    }

    [Fact]
    public void At_night_a_texture_already_in_the_cache_is_served_sharp()
    {
        var sun = new Daylight();
        Setup s = Streaming(nightPause: sun);
        StreamedTexture t = s.Streamer.Get(Texture())!;
        ReadLevel(s.Streamer, t, 0); // by day: the whole texture
        int downloads = s.Server.Requests.Count;

        sun.Offer(-20);
        Setup again = Streaming(sharing: s, nightPause: sun); // the next session finds it in the cache
        StreamedTexture cached = again.Streamer.Get(Texture())!;
        var (_, answer) = ReadLevel(again.Streamer, cached, 0);
        Assert.Equal(Served.Real, answer.Served);
        Assert.Equal(downloads, s.Server.Requests.Count);
    }

    [Fact]
    public async Task At_night_load_ahead_fetches_only_base_tiles_even_beside_the_aircraft()
    {
        var sun = new Daylight();
        sun.Offer(-20);
        Setup s = Streaming(nightPause: sun);
        var catalog = new TextureCatalog();
        using var warmer = new MipWarmer(catalog, s.Streamer, s.View, heavy: 2);
        StreamedTexture near = s.Streamer.Get(Texture())!;
        s.View.Update(new CameraReport(near.Lat, near.Lon, 2, null, null, false, DateTime.UtcNow));
        catalog.AddTerrain(VirtualPath.Of("terrain", Stem + ".ter"));

        warmer.StartWhatFits();
        await Until(() => s.Streamer.RealFrom(near) <= near.BaseMip);
        Assert.Equal([12], Zooms(s.Server));
    }

    [Fact]
    public void In_twilight_by_day_and_before_XPlane_sends_the_sun_the_photos_stream_in_full()
    {
        var sun = new Daylight();
        Setup s = Streaming(nightPause: sun);
        Assert.False(s.Streamer.PhotosPaused); // no sun yet
        sun.Offer(-3);
        Assert.False(s.Streamer.PhotosPaused); // dusk: the ground is still seen
        sun.Offer(-8);
        Assert.False(s.Streamer.PhotosPaused); // past civil twilight, but the sky still lights the ground

        StreamedTexture t = s.Streamer.Get(Texture())!;
        var (_, answer) = ReadLevel(s.Streamer, t, 0);
        Assert.Equal(Served.Real, answer.Served);
        Assert.Equal(16, Zooms(s.Server).Count(z => z == 14));
    }

    [Fact]
    public void When_the_sun_rises_the_next_read_gets_the_photo_again()
    {
        var sun = new Daylight();
        sun.Offer(-20);
        Setup s = Streaming(maxWait: 5, nightPause: sun);
        StreamedTexture t = s.Streamer.Get(Texture())!;
        Assert.Equal(Served.StandIn, ReadLevel(s.Streamer, t, 1).Answer.Served);

        sun.Offer(10);
        var (_, answer) = ReadLevel(s.Streamer, t, 1);
        Assert.Equal(Served.Real, answer.Served);
        Assert.Contains(13, Zooms(s.Server));
        Assert.Equal((1L, 1L), (s.Streamer.Reads, s.Streamer.NightReads));
    }

    // ---------------------------------------------------------------- load-ahead

    [Fact]
    public async Task Before_a_position_arrives_load_ahead_fetches_the_level_XPlane_reads_at_load()
    {
        // These 1024 px textures have their base at zoom 12 (256 px): the 512 px level X-Plane reads when it loads them
        // is level 1, four zoom 13 tiles, as a ZL18 texture's is in a real package.
        Setup s = Streaming();
        var catalog = new TextureCatalog();
        using var warmer = new MipWarmer(catalog, s.Streamer, s.View, heavy: 2);
        catalog.AddTerrain(VirtualPath.Of("terrain", "21904_35824_BI16.ter"));
        catalog.AddTerrain(VirtualPath.Of("terrain", "21904_35840_BI16.ter"));

        warmer.StartWhatFits();
        await Until(() => catalog.Entries.All(e => s.Streamer.RealFrom(s.Streamer.Get(e.Texture)!) <= 1));
        Assert.Equal(Enumerable.Repeat(13, 8), Zooms(s.Server));
    }

    [Fact]
    public async Task With_the_camera_beside_a_texture_load_ahead_fetches_it_in_full_and_the_far_one_at_the_level_XPlane_reads_at_load()
    {
        Setup s = Streaming();
        var catalog = new TextureCatalog();
        using var warmer = new MipWarmer(catalog, s.Streamer, s.View, heavy: 2);
        StreamedTexture near = s.Streamer.Get(Texture())!, far = s.Streamer.Get(Texture("21904_36144_BI16"))!; // 20 textures east
        s.View.Update(new CameraReport(near.Lat, near.Lon, 2, null, null, false, DateTime.UtcNow));
        catalog.AddTerrain(VirtualPath.Of("terrain", Stem + ".ter"));
        catalog.AddTerrain(VirtualPath.Of("terrain", "21904_36144_BI16.ter"));

        warmer.StartWhatFits();
        await Until(() => s.Streamer.RealFrom(near) == 0 && s.Streamer.RealFrom(far) <= MipWarmer.LoadMip(far));
        Assert.Equal(16, Zooms(s.Server).Count(z => z == 14));
        Assert.Equal(4, Zooms(s.Server).Count(z => z == 13));
        Assert.DoesNotContain(12, Zooms(s.Server));
    }

    [Fact]
    public void The_level_XPlane_reads_at_load_is_the_512_px_one_at_most_the_base()
    {
        // Extra (level +1): 8192 px textures, ZL16 from zoom 17, ZL18 from zoom 19, the low-zoom base at zoom 13.
        var extra = new TexturePlan(1, TextureSizing.MaxSize);
        var zl16 = new StreamedTexture(Texture(), new TextureName(21904, 35824, "BI", 16), extra, baseZoom: 13);
        var zl18 = new StreamedTexture(Texture("89376_140560_BI18"), new TextureName(89376, 140560, "BI", 18), extra, baseZoom: 13);

        // ZL16: the 512 px level is the base (four zoom 13 tiles); ZL18: four zoom 15 tiles, above its base level 6.
        Assert.Equal((4, 4, 512), (MipWarmer.LoadMip(zl16), zl16.BaseMip, zl16.Layout.SizeOf(4)));
        Assert.Equal((4, 6, 15), (MipWarmer.LoadMip(zl18), zl18.BaseMip, zl18.ZoomFor(4)));
        // A texture no larger than 512 px is read whole.
        Assert.Equal(0, MipWarmer.LoadMip(new StreamedTexture(Texture(), new TextureName(21904, 35824, "BI", 16), new TexturePlan(1, Limit: 512), baseZoom: 13)));
    }

    [Fact]
    public void A_tile_ahead_gives_the_land_photo_tiles_for_their_night_textures_not_the_water_overlays()
    {
        Setup s = Streaming();
        using var warmer = new MipWarmer(new TextureCatalog(), s.Streamer, s.View, heavy: 2);
        var tile = new SceneryTile(47, 11);
        string dsf = Path.Join(s.Roots.Source, tile.DsfPath);
        Directory.CreateDirectory(Path.GetDirectoryName(dsf)!);
        // 21904_35840 is a land tile and has a water overlay; 21904_35856 is only an overlay (no night texture).
        File.WriteAllBytes(dsf, UpcomingSceneryTests.Dsf("terrain_Water", "terrain/21904_35824_BI16.ter", "terrain/21904_35840_BI16.ter",
            "terrain/21904_35840_BI16_water_overlay.ter", "terrain/21904_35856_BI16_sea_overlay.ter"));
        using var upcoming = new UpcomingScenery(s.Roots.Source, s.View, new SceneryLoads(s.View), warmer);
        var nights = new List<TextureName>();

        Assert.Equal(3, upcoming.Ready(tile, nights));
        Assert.Equal(["21904_35824_BI16", "21904_35840_BI16"], nights.Select(n => n.Stem));
    }

    [Fact]
    public async Task A_tile_ahead_has_its_textures_fetched_at_the_level_XPlane_reads_at_load_before_it_loads_them()
    {
        Setup s = Streaming();
        using var warmer = new MipWarmer(new TextureCatalog(), s.Streamer, s.View, heavy: 2);
        var tile = new SceneryTile(47, 11);
        string dsf = Path.Join(s.Roots.Source, tile.DsfPath);
        Directory.CreateDirectory(Path.GetDirectoryName(dsf)!);
        File.WriteAllBytes(dsf, UpcomingSceneryTests.Dsf("terrain_Water", "terrain/21904_35824_BI16.ter", "terrain/21904_35840_BI16.ter",
            "terrain/21904_35840_BI16_water_overlay.ter"));
        using var upcoming = new UpcomingScenery(s.Roots.Source, s.View, new SceneryLoads(s.View), warmer);

        Assert.Equal(2, upcoming.Ready(tile)); // the overlay's texture is one of the two
        Assert.Equal(0, upcoming.Ready(tile)); // once
        Assert.Equal(0, upcoming.Ready(new SceneryTile(48, 11))); // not in the package

        warmer.StartWhatFits();
        StreamedTexture[] textures = [s.Streamer.Get(Texture())!, s.Streamer.Get(Texture("21904_35840_BI16"))!];
        await Until(() => textures.All(t => s.Streamer.RealFrom(t) <= MipWarmer.LoadMip(t)));
        Assert.Equal(Enumerable.Repeat(13, 8), Zooms(s.Server)); // their 512 px level: four zoom 13 tiles each
    }

    [Fact]
    public async Task A_tile_ahead_is_built_a_few_textures_at_a_time_but_what_XPlane_loads_meanwhile_is_not_held()
    {
        var downloads = new TaskCompletionSource();
        Setup s = Streaming(hold: _ => downloads.Task);
        var catalog = new TextureCatalog();
        using var warmer = new MipWarmer(catalog, s.Streamer, s.View, heavy: 2, upcoming: 1);
        var tile = new SceneryTile(47, 11);
        string dsf = Path.Join(s.Roots.Source, tile.DsfPath);
        Directory.CreateDirectory(Path.GetDirectoryName(dsf)!);
        File.WriteAllBytes(dsf, UpcomingSceneryTests.Dsf("terrain_Water", "terrain/21904_35824_BI16.ter", "terrain/21904_35840_BI16.ter",
            "terrain/21904_35856_BI16.ter"));
        using var upcoming = new UpcomingScenery(s.Roots.Source, s.View, new SceneryLoads(s.View), warmer);
        Assert.Equal(3, upcoming.Ready(tile));

        warmer.StartWhatFits();
        Assert.Equal(1, warmer.Queued); // one at a time, the others wait
        warmer.StartWhatFits();
        Assert.Equal(1, warmer.Queued);

        // X-Plane loads the tile before they are done: its textures are queued as loaded scenery, not held.
        catalog.AddTerrain(VirtualPath.Of("terrain", "21904_35840_BI16.ter"));
        catalog.AddTerrain(VirtualPath.Of("terrain", "21904_35856_BI16.ter"));
        warmer.StartWhatFits();
        Assert.Equal(3, warmer.Queued);

        downloads.SetResult();
        StreamedTexture[] textures = [.. new[] { "21904_35824_BI16", "21904_35840_BI16", "21904_35856_BI16" }.Select(n => s.Streamer.Get(Texture(n))!)];
        await Until(() => textures.All(t => s.Streamer.RealFrom(t) <= MipWarmer.LoadMip(t)));
    }

    [Fact]
    public void A_far_texture_XPlane_just_opened_is_fetched_at_its_load_level_as_soon_as_a_middle_distance_one()
    {
        Setup s = Streaming();
        using var warmer = new MipWarmer(new TextureCatalog(), s.Streamer, s.View, heavy: 2);
        StreamedTexture here = s.Streamer.Get(Texture())!;
        s.View.Update(new CameraReport(here.Lat, here.Lon, 2, null, null, false, DateTime.UtcNow));

        var target = warmer.Target(Texture("21904_36144_BI16"))!.Value; // 20 textures east: the distance asks for the base

        Assert.Equal((1, FetchPriority.Warm + 1), (target.Mip, target.Priority));
    }

    [Fact]
    public void Load_ahead_sorts_a_build_by_its_tiles_with_base_tiles_apart()
    {
        const MipWarmer.BuildKind Base = MipWarmer.BuildKind.Base, Small = MipWarmer.BuildKind.Small, Heavy = MipWarmer.BuildKind.Heavy;

        // 1024 px ZL16 textures: level 0 is 16 tiles at zoom 14, level 1 four at zoom 13, the base level 2 one at zoom 12.
        StreamedTexture zl16 = Streaming().Streamer.Get(Texture())!;
        Assert.Equal([Heavy, Small, Base, Base], Enumerable.Range(0, 4).Select(mip => MipWarmer.KindOf(zl16, mip)));

        // 4096 px ZL18 textures (Ultra): base level 6; level 4 is one tile at zoom 14, level 3 four, level 2 sixteen.
        // Level 4 costs what a base tile does, yet takes a small build's place, never a base tile's.
        StreamedTexture zl18 = Streaming(level: 0).Streamer.Get(Texture("90384_137776_BI18"))!;
        Assert.Equal(6, zl18.BaseMip);
        Assert.Equal([Heavy, Heavy, Heavy, Small, Small, Small, Base], Enumerable.Range(0, 7).Select(mip => MipWarmer.KindOf(zl18, mip)));
    }

    [Fact]
    public void Flying_towards_a_texture_load_ahead_plans_its_next_level_a_minute_before_XPlane_wants_it()
    {
        Setup s = Streaming();
        using var warmer = new MipWarmer(new TextureCatalog(), s.Streamer, s.View, heavy: 2);
        StreamedTexture here = s.Streamer.Get(Texture())!;
        VirtualPath ahead = Texture("21824_35824_BI16"); // five textures north, about 31 km to its centre
        // With k = 1830 this 1024 px texture is level 1 out to 25 km (22 km to its near edge): parked, it is level 2,
        // raised to level 1 (512 px) as what X-Plane reads when it loads it, but not near scenery's turn.
        s.View.Update(new CameraReport(here.Lat, here.Lon, 2, null, null, false, DateTime.UtcNow));
        var parked = warmer.Target(ahead)!.Value;
        Assert.Equal((1, FetchPriority.Warm + 1), (parked.Mip, parked.Priority));

        // At 120 m/s straight towards it, it is within 25 km in a minute: fetch level 1 now, as near scenery.
        s.View.Update(new CameraReport(here.Lat, here.Lon, 2, null, new Motion(120, 0), false, DateTime.UtcNow));
        var target = warmer.Target(ahead)!.Value;
        Assert.Equal((1, FetchPriority.NearWarm), (target.Mip, target.Priority));
    }

    // The textures next to the aircraft take 16 tiles of 0.6 s: longer than max-wait (0.2 s), well within near-wait (20 s).
    private Setup SlowNearBuilds() => Streaming(maxWait: 0.2, delay: _ => TimeSpan.FromMilliseconds(600));

    [Fact]
    public void A_teleport_after_a_flight_lets_the_textures_next_to_the_aircraft_wait_as_at_a_start()
    {
        // The test flight of 26 Oct: flown from one airport to another, then moved to a third from X-Plane's menu.
        // X-Plane stopped sending positions while it loaded the new place, and read the textures next to the
        // aircraft there a minute before it sent the first position: they must not get max-wait and a stand-in.
        Setup s = SlowNearBuilds();
        StreamedTexture there = s.Streamer.Get(Texture())!;
        s.View.Update(new CameraReport(there.Lat - 3, there.Lon, 300, null, new Motion(60, 0), false, DateTime.UtcNow - TimeSpan.FromSeconds(70)));
        Assert.False(s.View.Starting); // it flew

        var (_, answer) = ReadLevel(s.Streamer, there, 0);

        Assert.Equal((Band.Near, Served.Real), (answer.Band, answer.Served));
        Assert.True(s.View.Starting);
    }

    [Fact]
    public void In_flight_a_read_next_to_the_aircraft_still_waits_only_max_wait()
    {
        Setup s = SlowNearBuilds();
        StreamedTexture here = s.Streamer.Get(Texture())!;
        s.View.Update(new CameraReport(here.Lat, here.Lon, 300, null, new Motion(60, 0), false, DateTime.UtcNow)); // flying, positions coming

        var (_, answer) = ReadLevel(s.Streamer, here, 0);

        Assert.Equal(Band.Near, answer.Band);
        Assert.NotEqual(Served.Real, answer.Served); // a stand-in after 0.2 s: X-Plane is not held up in flight
        Assert.False(s.View.Starting);
    }

    [Fact]
    public void Positions_coming_back_while_flying_end_the_start_that_a_gap_began()
    {
        Setup s = SlowNearBuilds();
        StreamedTexture here = s.Streamer.Get(Texture())!;
        s.View.Update(new CameraReport(here.Lat, here.Lon, 300, null, new Motion(60, 0), false, DateTime.UtcNow - TimeSpan.FromSeconds(30)));
        s.View.NoteNearRead(); // no position for 30 s: taken for a load
        Assert.True(s.View.Starting);

        s.View.Update(new CameraReport(here.Lat, here.Lon, 300, null, new Motion(60, 0), false, DateTime.UtcNow)); // still flying after all
        Assert.False(s.View.Starting);
    }

    [Fact]
    public async Task A_read_in_flight_that_got_a_stand_in_notes_how_long_its_picture_took()
    {
        Setup s = SlowNearBuilds();
        StreamedTexture here = s.Streamer.Get(Texture())!;
        s.View.Update(new CameraReport(here.Lat, here.Lon, 300, null, new Motion(60, 0), false, DateTime.UtcNow));

        ReadLevel(s.Streamer, here, 0); // a stand-in after max-wait (0.2 s); the picture follows

        await Until(() => s.Streamer.Facts().FlightNeeded.Count == 1);
        StreamingFacts facts = s.Streamer.Facts();
        Assert.Equal((1, 1, 0, 0), (facts.FlightWaits, facts.FlightTimedOut, facts.StartWaits, facts.StartTimedOut));
        Assert.True(facts.FlightNeeded[0] > 0.2, $"needed {facts.FlightNeeded[0]} s, more than the 0.2 s it waited");
    }

    [Fact]
    public void A_read_next_to_the_aircraft_at_a_start_counts_as_a_start_wait()
    {
        Setup s = SlowNearBuilds();
        StreamedTexture here = s.Streamer.Get(Texture())!;
        Assert.True(s.View.Starting); // no position yet

        ReadLevel(s.Streamer, here, 0); // waits for the picture: well within near-wait

        StreamingFacts facts = s.Streamer.Facts();
        Assert.Equal((1, 0, 0L), (facts.StartWaits, facts.StartTimedOut, facts.FlightWaits));
        Assert.Single(facts.StartNeeded);
    }

    [Fact]
    public async Task Detailed_builds_take_turns_with_XPlanes_reads_first()
    {
        // Level -3: ZL16 builds download zoom 14. The first and the later build's tiles are held, so the order is certain.
        TaskCompletionSource firstHeld = Hold(), laterHeld = Hold();
        Setup s = Streaming(detailedBuilds: 1, hold: tile => ColumnOf(tile) switch { 35824 => firstHeld.Task, 35840 => laterHeld.Task, _ => null });
        Task<bool> first = s.Streamer.Warm(Texture(), 0, FetchPriority.Warm)!;           // takes the only slot
        await Until(() => Requested(s, 35824, 14));
        Task<bool> later = s.Streamer.Warm(Texture("21904_35840_BI16"), 0, FetchPriority.Warm)!;
        Task<bool> urgent = s.Streamer.Warm(Texture("21904_35856_BI16"), 0, FetchPriority.NearRead)!;
        await Until(() => s.Streamer.BuildsWaiting == 2);

        firstHeld.SetResult();
        // Had the later build gone first, it would hold the slot and the urgent one would never finish.
        Assert.True(await urgent.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.True(first.IsCompleted);
        Assert.False(later.IsCompleted); // the read that X-Plane waits for went ahead of it
        laterHeld.SetResult();
        Assert.True(await later);
    }

    [Fact]
    public async Task Small_builds_run_together_beside_a_full_size_one_within_the_build_memory()
    {
        // Level -2: 2048 px textures (19 MB to build), their level 2 is 512 px (1.2 MB). Room for two full-size builds:
        // with one running, the six small ones fit beside it together. Counted as slots, they would go one by one.
        // The small builds' tiles are held until all six are downloading at once, so no clock is involved: one by one,
        // the first would wait for the others forever.
        TaskCompletionSource allSmallStarted = Hold();
        var startedSmall = new System.Collections.Concurrent.ConcurrentDictionary<(int Row, int Column), byte>();
        Setup s = Streaming(level: -2, delay: z => z == 15 ? TimeSpan.FromMilliseconds(150) : TimeSpan.Zero, detailedBuilds: 2,
            hold: tile =>
            {
                if (RowOf(tile) == 21904 && ColumnOf(tile) == 35824) return null; // the full-size build
                startedSmall.TryAdd((RowOf(tile), ColumnOf(tile)), 0);
                if (startedSmall.Count == 6) allSmallStarted.TrySetResult();
                return allSmallStarted.Task;
            });
        Task<bool> full = s.Streamer.Warm(Texture(), 0, FetchPriority.Warm)!;
        string[] names = ["21904_35840_BI16", "21904_35856_BI16", "21920_35824_BI16", "21920_35840_BI16", "21920_35856_BI16", "21936_35824_BI16"];
        Task<bool>[] small = [.. names.Select(n => s.Streamer.Warm(Texture(n), 2, FetchPriority.Warm)!)];

        await Until(() => allSmallStarted.Task.IsCompleted);
        Assert.All(await Task.WhenAll(small), Assert.True);
        Assert.True(await full);
    }

    [Fact]
    public async Task The_weighted_gate_keeps_the_budget_and_lets_no_small_work_past_a_waiting_big_build()
    {
        var gate = new WeightedPriorityGate(budget: 100, maxEntries: 10);
        await gate.WaitAsync(60, () => FetchPriority.Warm);              // a big build runs
        Task big = gate.WaitAsync(60, () => FetchPriority.Warm);          // a second big one must wait for memory
        Task sameLevel = gate.WaitAsync(10, () => FetchPriority.Warm);    // would fit, but must not pass the waiting big one
        Task urgent = gate.WaitAsync(10, () => FetchPriority.NearRead);   // more urgent: goes first

        Assert.True(urgent.IsCompleted);
        Assert.False(big.IsCompleted);
        Assert.False(sameLevel.IsCompleted);
        Assert.Equal(70, gate.Used);

        gate.Release(10); // the urgent one: still no room for 60 beside the running big build
        Assert.False(big.IsCompleted);
        gate.Release(60); // the first big one ends: the waiting big one, then the small one behind it
        await Task.WhenAll(big, sameLevel);
        Assert.Equal(70, gate.Used);
    }

    [Fact]
    public void A_waiting_full_size_build_ahead_of_the_aircraft_does_not_hold_back_a_middle_read()
    {
        var gate = new WeightedPriorityGate(budget: 100, maxEntries: 10);
        _ = gate.WaitAsync(60, () => FetchPriority.NearWarm);                 // a full-size build ahead runs
        Task ahead = gate.WaitAsync(60, () => FetchPriority.NearWarm);        // the next one waits for memory
        Task read = gate.WaitAsync(10, () => FetchPriority.ForRead(2));       // X-Plane waits for a middle level

        Assert.True(read.IsCompleted);
        Assert.False(ahead.IsCompleted);
    }

    [Fact]
    public async Task The_weighted_gate_says_which_budget_holds_its_most_urgent_waiter_back()
    {
        var gate = new WeightedPriorityGate(budget: 100, maxEntries: 10, secondBudget: 100);
        Assert.Equal(GateLimit.None, gate.Limit);
        await gate.WaitAsync(80, 10, () => FetchPriority.Warm);
        Task memory = gate.WaitAsync(30, 10, () => FetchPriority.Warm);
        Assert.Equal(GateLimit.First, gate.Limit);

        Task tiles = gate.WaitAsync(10, 95, () => FetchPriority.NearRead); // more urgent: the one that counts
        Assert.Equal(GateLimit.Second, gate.Limit);

        gate.Release(80, 10);
        await tiles;
        Assert.Equal(GateLimit.Second, gate.Limit); // the other one now waits for tiles
        gate.Release(10, 95);
        await memory;
        Assert.Equal(GateLimit.None, gate.Limit);
    }

    [Fact]
    public async Task The_weighted_gate_lets_work_bigger_than_the_budget_in_alone_and_caps_the_count()
    {
        var gate = new WeightedPriorityGate(budget: 100, maxEntries: 2);
        await gate.WaitAsync(500, () => 0); // too big for the budget, but nothing else runs
        Task second = gate.WaitAsync(1, () => 0);
        Assert.False(second.IsCompleted);
        gate.Release(500);
        await second;
        await gate.WaitAsync(1, () => 0);
        Task third = gate.WaitAsync(1, () => 0); // two places only
        Assert.False(third.IsCompleted);
        gate.Release(1);
        await third;
    }

    [Fact]
    public void A_build_costs_16_x_16_tiles_at_the_textures_zoom_and_four_times_as_many_per_zoom_finer()
    {
        var zl16 = new TextureName(21904, 35824, "BI", 16);
        Assert.Equal(256, TextureStreamer.BuildTiles(zl16, 16));
        Assert.Equal(1024, TextureStreamer.BuildTiles(zl16, 17)); // Ultra
        Assert.Equal(4096, TextureStreamer.BuildTiles(zl16, 18)); // Extra
        Assert.Equal(4, TextureStreamer.BuildTiles(zl16, 13));    // a far level
        Assert.Equal(1, TextureStreamer.BuildTiles(zl16, 10));    // part of one tile
    }

    [Fact]
    public async Task The_weighted_gate_holds_work_back_when_the_tiles_run_out_though_memory_is_free()
    {
        var gate = new WeightedPriorityGate(budget: 1000, maxEntries: 10, secondBudget: 8192);
        await gate.WaitAsync(75, 4096, () => FetchPriority.Warm);
        await gate.WaitAsync(75, 4096, () => FetchPriority.Warm);      // the tiles are all in use
        Task third = gate.WaitAsync(75, 4096, () => FetchPriority.Warm); // memory has room, the tiles do not
        Assert.False(third.IsCompleted);
        Assert.Equal((150, 8192), (gate.Used, gate.SecondUsed));
        gate.Release(75, 4096);
        await third;
    }

    [Fact]
    public async Task Full_size_builds_take_turns_when_their_tiles_fill_the_budget()
    {
        // Level -2: a full-size ZL16 build downloads 64 tiles at zoom 15. Memory for ten, tiles for one: they go one by one.
        TaskCompletionSource firstHeld = Hold();
        Setup s = Streaming(level: -2, detailedBuilds: 10, buildTiles: 64, hold: tile => ColumnOf(tile) == 35824 ? firstHeld.Task : null);
        Task<bool> first = s.Streamer.Warm(Texture(), 0, FetchPriority.Warm)!;
        await Until(() => Requested(s, 35824, 15));
        Task<bool> second = s.Streamer.Warm(Texture("21904_35840_BI16"), 0, FetchPriority.Warm)!;
        await Until(() => s.Streamer.BuildsWaiting == 1);

        Assert.False(Requested(s, 35840, 15)); // the second waits while the first holds the tiles
        firstHeld.SetResult();
        Assert.True(await first);
        Assert.True(await second); // and starts when the first gives them back
    }

    [Fact]
    public async Task Builds_ahead_of_XPlane_leave_half_the_tiles_free_for_its_reads()
    {
        // Level -3: full-size builds of 16 tiles; tiles for two. Two ahead builds: only one runs, the other waits for the
        // ahead half; a read X-Plane waits for then starts at once beside the running one, without waiting for it.
        // The running ahead build's tiles are held until the read is done, so the read cannot have waited for it.
        TaskCompletionSource aheadHeld = Hold();
        Setup s = Streaming(level: -3, detailedBuilds: 10, buildTiles: 32, hold: tile => ColumnOf(tile) == 35824 ? aheadHeld.Task : null);
        Task<bool> ahead1 = s.Streamer.Warm(Texture(), 0, FetchPriority.Warm)!;
        await Until(() => Requested(s, 35824, 14));
        Task<bool> ahead2 = s.Streamer.Warm(Texture("21904_35840_BI16"), 0, FetchPriority.Warm)!;
        await Until(() => s.Streamer.BuildsWaiting == 1);

        StreamedTexture near = s.Streamer.Get(Texture("21904_35856_BI16"))!;
        var (_, answer) = await Task.Run(() => ReadLevel(s.Streamer, near, 0), TestContext.Current.CancellationToken) // X-Plane's read next to the aircraft
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(Served.Real, answer.Served);
        Assert.False(ahead1.IsCompleted);
        Assert.False(Requested(s, 35840, 14)); // the second ahead build still waits for the ahead half
        aheadHeld.SetResult();
        Assert.True(await ahead1);
        Assert.True(await ahead2);
    }

    // ---------------------------------------------------------------- the rest of the mount

    [Fact]
    public void The_overlay_streams_photo_textures_and_serves_complete_ones_as_files()
    {
        Setup s = Streaming();
        var overlay = new SceneryOverlay(s.Roots, null, lazyTerrainListing: false, streamer: s.Streamer);

        OverlayEntry entry = overlay.Open(@"\textures\" + Stem + ".dds");
        Assert.NotNull(entry.Streamed);
        Assert.Null(entry.Backing);

        ReadLevel(s.Streamer, entry.Streamed, 0); // near: the whole texture is built and cached
        Assert.Equal(s.Roots.CachedFile(Texture()), overlay.Open(@"\textures\" + Stem + ".dds").Backing);

        _tree.WritePngHeader("source/textures/20624_36576_ZL16.png", 1024); // a mask's name is never streamed
        Assert.Throws<NtStatusException>(() => overlay.Open(@"\textures\20624_36576_ZL16.dds"));
    }

    [Fact]
    public void Overlay_rebuilds_an_old_cached_texture_when_its_replacement_changes()
    {
        VirtualPath path = Texture();
        Setup original = Streaming();
        StreamedTexture texture = original.Streamer.Get(path)!;
        ReadLevel(original.Streamer, texture, 0);
        string cached = Assert.IsType<string>(original.Roots.CachedFile(path));

        var selection = new ImageryChoice("bing", null, 0, DisableAutomaticColourCorrection: true);
        var rules = ImageryReplacements.Load(original.Roots.Cache).WithChoice([texture.Name], selection);
        Setup edited = Streaming(sharing: original, replacements: rules);
        var overlay = new SceneryOverlay(edited.Roots, null, lazyTerrainListing: false, streamer: edited.Streamer);

        OverlayEntry pending = overlay.Open(path);
        Assert.Null(pending.Backing);
        Assert.NotNull(pending.Streamed);
        ReadLevel(edited.Streamer, pending.Streamed, 0);
        Assert.True(File.Exists(cached + ".imagery"));
        Assert.Equal(cached, overlay.Open(path).Backing);
    }

    [Fact]
    public void A_package_definition_without_LOAD_CENTER_gets_one()
    {
        _tree.WriteText($"source/terrain/{Stem}.ter", "A\n800\nTERRAIN\n\nBASE_TEX_NOWRAP ../textures/" + Stem + ".dds\nNO_ALPHA\n");
        var roots = new SceneryRoots(_tree.PathOf("source"), _tree.PathOf("cache"), null, new TexturePlan(-3, TextureSizing.MaxSize));
        string definition = System.Text.Encoding.UTF8.GetString(new TerrainDefinitions(roots, decals: null).Resolve(VirtualPath.Of("terrain", Stem + ".ter"))!);
        Assert.Matches(@"TERRAIN\nLOAD_CENTER 51\.0\d+ 16\.8\d+ 6\d{3} 1024\n\nBASE_TEX_NOWRAP", definition);
        Assert.Contains("BASE_TEX_NOWRAP ../textures/" + Stem + ".dds", definition, StringComparison.Ordinal);
    }

    [Fact]
    public void Settings_turn_streaming_on_by_default_and_check_its_waits()
    {
        MountSettings Parse(params string[] extra)
        {
            Directory.CreateDirectory(_tree.PathOf("source"));
            return MountSettings.FromValues(TestSettings.Of(
                [$"source = {_tree.PathOf("source")}", $"cache = {_tree.PathOf("cache")}", $"mountpoint = {_tree.PathOf("mount")}", "texture-provider = bing", .. extra]));
        }
        MountSettings defaults = Parse();
        Assert.True(defaults.MipStreaming);
        Assert.Equal((60.0, 6.0, (double?)null, false), (defaults.NearWait, defaults.MaxWait, defaults.PagingK, defaults.ReadLog)); // the read log only on demand
        Assert.False(Parse("mip-streaming = off").MipStreaming);
        Assert.Equal(1700, Parse("paging-k = 1700").PagingK);
        Assert.Null(Parse("paging-k = auto").PagingK);
        MountSettings afterTestMode = Parse("level-change = -2", "consistent-imagery = on", "consistent-zoom-balanced = 16");
        var texture = new StreamedTexture(Texture(), new TextureName(21904, 35824, "BI", 16),
            afterTestMode.Textures, TileStore.DefaultMaxZoom);
        Assert.Equal(15, texture.FetchZoom);
        Assert.Equal(13, texture.ZoomFor(texture.BaseMip));
        Assert.True(afterTestMode.AutomaticImageryRepair);
        Assert.Equal(defaults.ProvisionalLod, afterTestMode.ProvisionalLod);
        Assert.Throws<SettingsException>(() => Parse("max-wait = 99"));
        Assert.Throws<SettingsException>(() => Parse("paging-k = 5"));
    }
}

/// <summary>The paging model, the download queue's order and the low-zoom base.</summary>
public sealed class StreamingPartsTests : IDisposable
{
    private readonly TempTree _tree = new();

    public void Dispose() => _tree.Dispose();

    [Fact]
    public void The_paging_model_doubles_each_level_from_the_textures_near_edge()
    {
        Assert.Equal(4570, PagingModel.GuessK(2560, 70), 0);
        Assert.Equal(7989, PagingModel.GuessK(3840, 62), 0); // the measured screen: about the default and the measured k (7500-8203)
        Assert.Equal(8000, new PagingModel().K);
        // As measured in flight (k = 7650): a 2048 px, 6159 m ZL16 texture was read at full detail from 25.8 km to its
        // centre, level 1 from 48.4 km, level 2 from 93 km: 22.7, 45.3 and 89.9 km to its near edge, each twice the last.
        var model = new PagingModel(7650);
        Assert.Equal(26.1, model.Threshold(0, 6159, 2048) / 1000, 1);
        Assert.Equal(49.1, model.Threshold(1, 6159, 2048) / 1000, 1);
        Assert.Equal(95.1, model.Threshold(2, 6159, 2048) / 1000, 1);
        Assert.Equal([0, 0, 1, 1, 2, 3], new[] { 5_000.0, 25_800, 26_200, 48_400, 49_200, 96_000 }.Select(d => model.MipFor(d, 6159, 2048)));
        Assert.Equal(0, PagingModel.X(2_000, 6159, 2048)); // inside the texture itself
        Assert.Equal(7650, PagingModel.Estimate(model.Threshold(0, 6159, 2048), 0, 6159, 2048), 6);
        Assert.Equal(7650, PagingModel.Estimate(model.Threshold(3, 6159, 2048), 3, 6159, 2048), 6);
    }

    [Fact]
    public void A_guess_from_XPlanes_screen_never_replaces_a_k_the_user_set()
    {
        var auto = new PagingModel();
        auto.UseScreen(1920, 90);
        Assert.Equal(2400, auto.K, 0);
        var set = new PagingModel(1500);
        set.UseScreen(1920, 90);
        Assert.Equal(1500, set.K);
    }

    [Fact]
    public async Task Downloads_wait_in_priority_order_and_a_raised_one_moves_up()
    {
        var gate = new PriorityGate(1);
        await gate.WaitAsync(() => 0); // the only slot is taken
        var order = new List<string>();
        Task Waiter(string name, FetchTicket ticket) => gate.WaitAsync(ticket).ContinueWith(_ =>
        {
            lock (order) order.Add(name);
            gate.Release();
        }, TaskScheduler.Default);

        var background = new FetchTicket(FetchPriority.Background);
        Task[] waiters =
        [
            Waiter("background", background),
            Waiter("middle read", new FetchTicket(FetchPriority.ForRead(2))),
            Waiter("big middle read", new FetchTicket(FetchPriority.ForRead(1))),
            Waiter("near read", new FetchTicket(FetchPriority.NearRead)),
            Waiter("near ahead", new FetchTicket(FetchPriority.NearWarm)),
            Waiter("warm", new FetchTicket(FetchPriority.Warm)),
        ];
        background.Raise(FetchPriority.ForRead(0)); // X-Plane now waits for what it was fetching
        gate.Release();
        await Task.WhenAll(waiters);
        // Every read X-Plane waits for goes before the work ahead of the aircraft, even next to it.
        Assert.Equal(["near read", "background", "big middle read", "middle read", "near ahead", "warm"], order);
    }

    [Fact]
    public async Task The_low_zoom_base_keeps_tiles_up_to_zoom_13_for_later_sessions()
    {
        var server = new FakeTileServer();
        var store = new TileStore(_tree.PathOf("base"));
        Assert.Equal(13, store.MaxZoom); // Bing's zoom 12 is other, lighter imagery: the base starts at 13
        using (var tiles = new TileSource("test", FakeTileServer.Template, 4, handler: server) { Store = store })
        {
            await tiles.GetTileAsync(10, 20, 13, false, new TileStats());
            await tiles.GetTileAsync(10, 20, 14, false, new TileStats());
        }
        using var later = new TileSource("test", FakeTileServer.Template, 4, handler: server) { Store = store };
        Assert.NotNull(later.TryGetStored(10, 20, 13));
        Assert.Null(later.TryGetStored(10, 20, 14)); // finer zooms are not kept
        byte[] tile = await later.GetTileAsync(10, 20, 13, false, new TileStats());
        Assert.Equal([40, 90, 160], tile[..3]);
        Assert.Equal(2, server.Requests.Count); // the zoom 13 tile came from disk the second time
    }

    [Fact]
    public void The_read_log_writes_reads_and_the_camera_as_csv()
    {
        string folder = _tree.PathOf("logs");
        string reads, camera;
        using (ReadLog log = ReadLog.Start(folder))
        {
            log.Open("My, package", VirtualPath.Of("textures", "a.dds"), "streamed");
            log.Read(new ReadRecord("My, package", VirtualPath.Of("textures", "a.dds"), 128, 4096, 0, 0, "near", "real", 12, 2500, 6000, 4096));
            log.Camera(new CameraReport(51.1, 16.9, 300, 420, new Motion(60, 90), false, DateTime.UtcNow), 1200, 25_000_000);
            log.Camera(new CameraReport(51.1, 16.9, 300, 420, null, false, DateTime.UtcNow)); // no tile source: no download totals
            log.Cpu(0.853, 0.29);
            log.Cpu(null, 0.05); // Windows did not say
            (reads, camera) = (log.ReadsPath, log.CameraPath);
        }
        string[] lines = File.ReadAllLines(reads);
        Assert.Equal(3, lines.Length);
        Assert.EndsWith(",\"My, package\",read,textures/a.dds,128,4096,0,0,near,real,12,2500,6000,4096,", lines[2], StringComparison.Ordinal);
        Assert.Contains(",\"My, package\",open,textures/a.dds,", lines[1], StringComparison.Ordinal);
        string[] cameraLines = File.ReadAllLines(camera);
        Assert.EndsWith(",windows_cpu_pct,orthostreamxp_cpu_pct", cameraLines[0], StringComparison.Ordinal);
        Assert.EndsWith(",51.100000,16.900000,300.0,420.0,117,90,1200,25000000,,", cameraLines[1], StringComparison.Ordinal);
        Assert.EndsWith(",51.100000,16.900000,300.0,420.0,,,,,,", cameraLines[2], StringComparison.Ordinal);
        Assert.EndsWith(",,,,,,,,,85.3,29.0", cameraLines[3], StringComparison.Ordinal);
        Assert.EndsWith(",,,,,,,,,,5.0", cameraLines[4], StringComparison.Ordinal);
        Assert.All(cameraLines, line => Assert.Equal(10, line.Count(c => c == ','))); // every row has every column
    }

    [Fact]
    public void The_fit_finds_k_from_where_each_level_was_read()
    {
        var model = new PagingModel(7800);
        var random = new Random(3);
        var samples = new List<(double X, int Mip)>();
        for (int i = 0; i < 2000; i++)
        {
            double distance = 1000 + random.NextDouble() * 190_000, size = 6159;
            samples.Add((PagingModel.X(distance, size, 2048), model.MipFor(distance, size, 2048)));
        }
        PagingFit fit = PagingCalibration.Fit(samples)!;
        Assert.InRange(fit.K, 7400, 8200);
        Assert.Equal(1, fit.Agreement, 3);
        Assert.Null(PagingCalibration.Fit(samples.Take(5).ToList())); // too few reads
    }

    /// <summary>X-Plane's reads of one handle, in order, and the level each one asks for.</summary>
    private static int?[] Wanted(DdsLayout layout, params (long Offset, int Length)[] reads)
    {
        var cursor = new ReadCursor();
        return [.. reads.Select(r =>
        {
            long end = r.Offset + r.Length;
            bool header = ReadPattern.IsHeaderChunk(layout, r.Offset, end);
            int? wanted = ReadPattern.WantedLevel(layout, cursor, Math.Max(r.Offset, Dds.HeaderSize), end, header).Wanted;
            ReadPattern.NoteRead(cursor, end, header);
            return wanted;
        })];
    }

    [Fact]
    public void The_level_XPlane_is_after_follows_its_64_KB_chunks()
    {
        DdsLayout layout = DdsLayout.For(2048);
        long tail = layout.Length - 64312;
        // Full detail (a real sequence): the header chunk, the coarse tail, then level 0 read on from 65536.
        Assert.Equal([null, 3, 0, null, null], Wanted(layout, (0, 65536), (tail, 64312), (65536, 65536), (131072, 98304), (229376, 196608)));
        // Level 1 (a real sequence): the chunk from 2097152 starts with level 0's last 128 bytes, but X-Plane is after
        // level 1 (taking it for full detail cost 256 tiles instead of 16); then the next pieces of that read.
        Assert.Equal([null, 1, null, null], Wanted(layout, (0, 65536), (2097152, 65536), (2162688, 65536), (2228224, 131072)));
        // Level 3 on the loading screen: the tail chunk starts 20 KB inside level 2.
        Assert.Equal([null, 3], Wanted(layout, (0, 65536), (tail, 64312)));
    }

    [Fact]
    public void Full_detail_reads_place_the_aircraft_until_XPlane_sends_its_position()
    {
        var view = new ViewTracker();
        var moves = new List<CameraReport>();
        view.Moved += moves.Add;
        view.NoteSharpRead(51.0, 17.0);
        view.NoteSharpRead(51.2, 17.2);
        Assert.True(view.Current!.Inferred);
        Assert.Equal(51.1, view.Current.Lat, 6);
        Assert.Equal(2, moves.Count); // the first estimate, then one that moved by more than 1.5 km

        view.Update(new CameraReport(51.1, 17.1, 2, null, null, false, DateTime.UtcNow));
        Assert.False(view.Current!.Inferred);
        Assert.Equal(3, moves.Count); // the real position replaces the estimate, however close
        view.NoteSharpRead(52, 18); // ignored while X-Plane sends positions
        Assert.False(view.Current!.Inferred);
    }

    [Fact]
    public void The_estimate_averages_every_full_detail_read_of_the_last_minute()
    {
        // X-Plane reads one scenery tile after another: the first reads all lie to one side of the aircraft.
        var view = new ViewTracker();
        for (int i = 0; i < 40; i++) view.NoteSharpRead(50.8, 17.3);
        for (int i = 0; i < 40; i++) view.NoteSharpRead(51.6, 16.7);
        Assert.Equal(51.2, view.Current!.Lat, 6);
        Assert.Equal(17.0, view.Current.Lon, 6);
    }
}
