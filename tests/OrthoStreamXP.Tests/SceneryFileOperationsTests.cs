using System.Buffers.Binary;
using System.Text;
using OrthoStreamXP.Scenery;
using OrthoStreamXP.Setup;
using OrthoStreamXP.Textures;

namespace OrthoStreamXP.Tests;

public sealed class SceneryFileOperationsTests : IDisposable
{
    private readonly TempTree _tree = new();

    public void Dispose() => _tree.Dispose();

    private SceneryFileOperations Operations(bool lazy = false) => new(
        new SceneryOverlay(new SceneryRoots(_tree.PathOf("source"), _tree.PathOf("cache"), _tree.PathOf("store"),
            new TexturePlan(-2)), null, lazy), null, "Test", null, null, null, null);

    [Fact]
    public void Open_handle_keeps_bytes_and_metadata_after_replacement()
    {
        string file = _tree.WriteText("source/Earth nav data/tile.dsf", "original");
        var path = VirtualPath.Parse(@"\Earth nav data\tile.dsf");
        SceneryFileOperations files = Operations();
        string replacement = _tree.WriteText("replacement", "new");
        var handle = files.Open(path);
        try
        {
            SceneryFileMetadata before = files.Stat(handle);
            if (!OperatingSystem.IsWindows())
            {
                File.Move(replacement, file, overwrite: true);
                Assert.Equal(before, files.Stat(handle));
                Assert.Equal(3, files.Stat(path).Length);
            }
            byte[] buffer = new byte[10];
            Assert.Equal(5, files.Read(handle, 3, buffer));
            Assert.Equal("ginal"u8.ToArray(), buffer[..5]);
            Assert.Equal(new byte[5], buffer[5..]);
            Assert.Equal(0, files.Read(handle, long.MaxValue, buffer));
            Assert.Equal(0, files.Read(handle, 0, Span<byte>.Empty));
            Assert.Throws<ArgumentOutOfRangeException>(() => files.Read(handle, -1, buffer));
        }
        finally
        {
            files.Close(handle);
        }
        files.Close(handle);
        Assert.Throws<ObjectDisposedException>(() => files.Stat(handle));
        if (OperatingSystem.IsWindows())
        {
            File.Move(replacement, file, overwrite: true);
            Assert.Equal(3, files.Stat(path).Length);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Terrain_metadata_matches_open_and_listing_respects_lazy_mode(bool lazy)
    {
        _tree.WriteText("source/terrain/21904_35824_BI16.ter", "A\n800\nTERRAIN\n");
        SceneryFileOperations files = Operations(lazy);
        var directory = files.Open(VirtualPath.Parse("/terrain"));
        try
        {
            var path = VirtualPath.Parse("/terrain/21904_35824_BI16.ter");
            SceneryFileMetadata metadata = files.Stat(path);
            Assert.Throws<UnauthorizedAccessException>(() => files.Read(directory, 0, new byte[1]));
            var listing = files.ListDirectory(directory);
            if (lazy) Assert.Empty(listing);
            else Assert.Equal(metadata, Assert.Single(listing).Metadata);
            Assert.Same(listing, files.ListDirectory(directory));
            var handle = files.Open(path);
            try
            {
                byte[] content = new byte[metadata.Length];
                Assert.Equal(content.Length, files.Read(handle, 0, content));
                Assert.Contains("LOAD_CENTER", System.Text.Encoding.UTF8.GetString(content), StringComparison.Ordinal);
            }
            finally
            {
                files.Close(handle);
            }
        }
        finally
        {
            files.Close(directory);
        }
    }

    [Fact]
    public void Backing_lookup_preserves_masks_and_texture_store_priority()
    {
        _tree.WritePngHeader("source/_textures/21904_35824_ZL16.png", 1024);
        _tree.WriteText("store/21904_35824_BI16.dds", "from store");
        SceneryFileOperations files = Operations();
        var missing = Assert.Throws<NtStatusException>(() => files.Stat(VirtualPath.Parse("/textures/21904_35824_ZL16.dds")));
        Assert.Equal(NtStatus.ObjectNameNotFound, missing.Status);
        var path = VirtualPath.Parse("/textures/21904_35824_BI16.dds");
        var handle = files.Open(path);
        try
        {
            byte[] bytes = new byte[10];
            Assert.Equal(bytes.Length, files.Read(handle, 0, bytes));
            Assert.Equal("from store"u8.ToArray(), bytes);
        }
        finally
        {
            files.Close(handle);
        }
    }

    [Theory]
    [InlineData("DXT1", 8, true)]
    [InlineData("DXT3", 16, true)]
    [InlineData("DXT5", 16, true)]
    [InlineData("DXT1", 8, false)]
    [InlineData("DX10", 16, false)]
    public void Colour_reads_transform_only_supported_whole_blocks_without_changing_the_cache(
        string format, int blockSize, bool transformed)
    {
        var roots = new SceneryRoots(_tree.PathOf("source"), _tree.PathOf("cache"), null, new TexturePlan(-2));
        var path = VirtualPath.Of("textures", "21904_35824_BI16.dds");
        string disk = roots.CachePath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(disk)!);
        byte[] image = new byte[Dds.HeaderSize + 4 * blockSize];
        "DDS "u8.CopyTo(image);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(12), 8);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(16), format == "DXT1" && !transformed ? 4 : 8);
        Encoding.ASCII.GetBytes(format, image.AsSpan(84, 4));
        for (int start = Dds.HeaderSize; start < image.Length; start += blockSize)
            BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(start + blockSize - 8), 0xffff);
        File.WriteAllBytes(disk, image);

        ushort[] table = new ushort[65536];
        table[0xffff] = 0x7bef;
        var overlay = new SceneryOverlay(roots, null, false);
        var files = new SceneryFileOperations(overlay, null, "test", null, null, null, table);
        SceneryHandle handle = files.Open(path);
        try
        {
            int offset = Dds.HeaderSize + blockSize / 2;
            int count = 2 * blockSize;
            byte[] expected = image.AsSpan(offset, count).ToArray();
            if (transformed) PhotoColours.Apply(expected, offset, blockSize, table);
            byte[] observed = new byte[count];
            Assert.Equal(count, files.Read(handle, offset, observed));
            Assert.Equal(expected, observed);
            Assert.Equal(transformed, !observed.AsSpan().SequenceEqual(image.AsSpan(offset, count)));
            Assert.Equal(image, File.ReadAllBytes(disk));
        }
        finally
        {
            files.Close(handle);
        }
    }

    [Fact]
    public async Task Streamed_stat_has_no_open_side_effects_and_close_balances_concurrent_releases()
    {
        var disposables = new List<IDisposable>();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            StreamingFixture fixture = StreamingFixture.Create(_tree, disposables, hold: _ => held.Task);
            var path = VirtualPath.Of("textures", "21904_35824_BI16.dds");
            StreamedTexture texture = fixture.Streamer.Get(path)!;
            fixture.FlyPast(texture);
            _tree.WriteText("source/Earth nav data/+50+010/+51+016.dsf", "DSF");
            var tile = new SceneryTile(51, 16);
            var dsf = VirtualPath.Parse(tile.DsfPath);
            var loads = new SceneryLoads(fixture.View);
            AreaUsage usage = AreaUsage.Load(fixture.Roots.Cache);
            AreaName area = AreaName.Of(texture.Name);
            var overlay = new SceneryOverlay(fixture.Roots, null, false, streamer: fixture.Streamer);
            var log = ReadLog.Start(_tree.PathOf("logs"));
            try
            {
                var files = new SceneryFileOperations(overlay, log, "test", null, usage, loads, null);
                Assert.Equal(texture.Layout.Length, files.Stat(path).Length);
                Assert.Equal(3, files.Stat(dsf).Length);
                Assert.Equal(0, texture.OpenHandles);
                Assert.False(loads.Seen(tile));
                Assert.Null(usage.LastUsed(area));

                files.Close(files.Open(dsf));
                Assert.True(loads.Seen(tile));

                SceneryHandle handle = files.Open(path);
                SceneryHandle second = files.Open(path);
                try
                {
                    Assert.Equal(2, texture.OpenHandles);
                    Assert.NotNull(usage.LastUsed(area));
                    byte[] header = new byte[Dds.HeaderSize];
                    Assert.Equal(header.Length, files.Read(handle, 0, header));
                    Assert.Equal(texture.Layout.Header.ToArray(), header);
                    CancellationToken token = TestContext.Current.CancellationToken;
                    await Task.WhenAll(Task.Run(() => files.Close(handle), token), Task.Run(() => files.Close(handle), token));
                    Assert.Equal(1, texture.OpenHandles);
                    Assert.Throws<ObjectDisposedException>(() => files.Read(handle, 0, header));
                    Assert.Equal(header.Length, files.Read(second, 0, header));
                }
                finally
                {
                    files.Close(handle);
                    files.Close(second);
                }
                Assert.Equal(0, texture.OpenHandles);
                Assert.Throws<NtStatusException>(() => files.Open(VirtualPath.Parse("/absent")));
            }
            finally
            {
                log.Dispose();
            }
            string[] records = File.ReadAllLines(log.ReadsPath);
            Assert.Equal(3, records.Count(line => line.Contains(",test,open,", StringComparison.Ordinal)));
            Assert.Equal(2, records.Count(line => line.Contains(",test,read,", StringComparison.Ordinal)));
            Assert.Contains(records, line => line.Contains(",test,open,textures/21904_35824_BI16.dds,", StringComparison.Ordinal));
        }
        finally
        {
            held.TrySetResult();
            foreach (IDisposable item in disposables.AsEnumerable().Reverse()) item.Dispose();
        }
    }

    [Fact]
    public void Night_textures_have_a_traversable_parent_and_read_the_same_bytes_in_pieces()
    {
        using var painting = new NightPainting(new NightPainter(new RoadNetworks([])), 1);
        var roots = new SceneryRoots(_tree.PathOf("source"), _tree.PathOf("cache"), null, new TexturePlan(-2));
        var night = new NightTextures(roots.Cache, _ => 64, painting);
        var overlay = new SceneryOverlay(roots, null, false, night: night);
        var files = new SceneryFileOperations(overlay, null, "", null, null, null, null);
        VirtualPath directory = VirtualPath.Of(NightTextures.Folder);
        Assert.True(files.Stat(directory).IsDirectory);
        Assert.Contains(overlay.List(VirtualPath.Parse("/")), item => item.Name == NightTextures.Folder);
        var path = directory.Child("21904_35824_BI16_LIT.dds");
        SceneryHandle handle = files.Open(path);
        try
        {
            var texture = overlay.Open(path).Night!;
            byte[] header = new byte[Dds.HeaderSize], tail = new byte[16];
            Assert.Equal(header.Length, files.Read(handle, 0, header));
            Assert.Equal(texture.Layout.Header.ToArray(), header);
            Assert.Equal(7, files.Read(handle, handle.Length - tail.Length, tail.AsSpan(0, 7)));
            Assert.Equal(9, files.Read(handle, handle.Length - 9, tail.AsSpan(7)));
            Assert.Equal(new byte[16], tail);
        }
        finally
        {
            files.Close(handle);
        }
    }
}
