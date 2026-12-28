using System.Net;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using OrthoStreamXP.Gui;
using SkiaSharp;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class StreetMapTilesTests(HeadlessSession fixture)
{
    [Fact]
    public Task Four_workers_replace_queued_demand_and_discard_late_shutdown_results() => fixture.Dispatch(async () =>
    {
        using var tree = new TempTree();
        var clock = new Clock();
        using var http = new Requests();
        await using var tiles = new StreetMapTiles(http, tree.PathOf("osm"), clock);
        StreetMapTile[] first = Enumerable.Range(0, 7).Select(x => new StreetMapTile(5, x, 1)).ToArray();
        StreetMapTile nearest = new(5, 19, 1), farther = new(5, 20, 1);
        int published = 0;
        tiles.TileLoaded += (_, _) =>
        {
            Assert.True(Dispatcher.UIThread.CheckAccess());
            published++;
        };
        try
        {
            tiles.Want(first);
            Request[] active = new Request[4];
            for (int i = 0; i < active.Length; i++) active[i] = await http.NextAsync();
            Assert.Equal(new[] { 0, 1, 2, 3 }, active.Select(request => request.X).Order());
            tiles.Want([nearest, nearest, farther, first[0]]);
            Assert.False(http.HasPending);
            active[0].Reply(Png());
            Request replacement = await http.NextAsync();
            Assert.Equal(nearest.X, replacement.X);
            Assert.Equal(4, http.Peak);
            Assert.Equal(1, published);
            Assert.Equal("https://tile.openstreetmap.org/5/19/1.png", replacement.Uri.AbsoluteUri);
            Assert.StartsWith("OrthoStreamXP/1.1.0 ", replacement.Agent, StringComparison.Ordinal);
            active[1].Reply(Png());
            Request last = await http.NextAsync();
            Assert.Equal(farther.X, last.X);
            var closing = tiles.DisposeAsync();
            Assert.False(closing.IsCompleted);
            replacement.Reply(Png());
            last.Reply(Png());
            active[2].Reply(Png());
            active[3].Reply(Png());
            await closing;
            Assert.Equal(2, published);
            Assert.False(http.HasPending);
            Assert.Null(tiles.TryGet(nearest));
        }
        finally
        {
            tiles.Want([]);
            http.ReleaseOutstanding();
        }
    });

    [Fact]
    public Task Disk_freshness_fallback_and_retry_use_utc_and_validate_before_replacing() => fixture.Dispatch(async () =>
    {
        using var tree = new TempTree();
        var clock = new Clock();
        byte[] png = Png();
        using var http = new Requests();
        await using var tiles = new StreetMapTiles(http, tree.PathOf("osm"), clock);
        var fresh = new StreetMapTile(5, 1, 1);
        var stale = new StreetMapTile(5, 2, 1);
        var badDisk = new StreetMapTile(5, 3, 1);
        var missing = new StreetMapTile(5, 4, 1);
        tree.WriteBytes("osm/5/1/1.png", png);
        tree.WriteBytes("osm/5/2/1.png", png);
        tree.WriteBytes("osm/5/3/1.png", [1, 2, 3]);
        File.SetLastWriteTimeUtc(PathFor(fresh), clock.GetUtcNow().UtcDateTime.AddDays(-14).AddSeconds(1));
        File.SetLastWriteTimeUtc(PathFor(stale), clock.GetUtcNow().UtcDateTime.AddDays(-14));
        File.SetLastWriteTimeUtc(PathFor(badDisk), clock.GetUtcNow().UtcDateTime);

        tiles.Want([fresh]);
        await tiles.WhenCurrentLoadsCompleteAsync();
        Assert.NotNull(tiles.TryGet(fresh));
        Assert.False(http.HasPending);

        tiles.Want([stale]);
        Request offline = await http.NextAsync();
        Assert.Equal(stale.X, offline.X);
        offline.Fail();
        await tiles.WhenCurrentLoadsCompleteAsync();
        Assert.NotNull(tiles.TryGet(stale));
        Assert.Equal(png, File.ReadAllBytes(PathFor(stale)));

        tiles.Want([badDisk]);
        (await http.NextAsync()).Reply(png);
        await tiles.WhenCurrentLoadsCompleteAsync();
        Assert.NotNull(tiles.TryGet(badDisk));
        Assert.Equal(png, File.ReadAllBytes(PathFor(badDisk)));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(PathFor(badDisk))!, "*.partial"));

        tiles.Want([missing]);
        (await http.NextAsync()).Reply([0, 1, 2, 3]);
        await tiles.WhenCurrentLoadsCompleteAsync();
        Assert.Null(tiles.TryGet(missing));
        Assert.False(File.Exists(PathFor(missing)));
        clock.Advance(TimeSpan.FromSeconds(119));
        tiles.Want([missing]);
        await tiles.WhenCurrentLoadsCompleteAsync();
        Assert.False(http.HasPending);
        clock.Advance(TimeSpan.FromSeconds(1));
        tiles.Want([missing]);
        (await http.NextAsync()).Reply(png);
        await tiles.WhenCurrentLoadsCompleteAsync();
        Assert.NotNull(tiles.TryGet(missing));
        Assert.Equal(png, File.ReadAllBytes(PathFor(missing)));

        string PathFor(StreetMapTile tile) => tree.PathOf(FormattableString.Invariant($"osm/{tile.Zoom}/{tile.X}/{tile.Y}.png"));
    });

    [Fact]
    public Task Profiled_png_preserves_the_stored_channels_and_a_bad_refresh_leaves_the_stale_file() => fixture.Dispatch(async () =>
    {
        using var tree = new TempTree();
        var clock = new Clock();
        byte[] png = ProfiledPng();
        Assert.True(png.AsSpan().IndexOf("iCCP"u8) >= 0 || png.AsSpan().IndexOf("gAMA"u8) >= 0);
        var profiled = new StreetMapTile(5, 1, 1);
        var stale = new StreetMapTile(5, 2, 1);
        string file = tree.WriteBytes("osm/5/2/1.png", png);
        File.SetLastWriteTimeUtc(file, clock.GetUtcNow().UtcDateTime.AddDays(-14));
        using var http = new Requests();
        await using var tiles = new StreetMapTiles(http, tree.PathOf("osm"), clock);

        tiles.Want([profiled]);
        (await http.NextAsync()).Reply(png);
        await tiles.WhenCurrentLoadsCompleteAsync();
        var image = Assert.IsType<WriteableBitmap>(tiles.TryGet(profiled));
        using (var frame = image.Lock())
        {
            var bgra = new byte[4];
            Marshal.Copy(frame.Address + frame.RowBytes, bgra, 0, bgra.Length);
            Assert.Equal(new byte[] { 19, 41, 218, 255 }, bgra);
        }

        tiles.Want([stale]);
        (await http.NextAsync()).Reply([1, 2, 3]);
        await tiles.WhenCurrentLoadsCompleteAsync();
        Assert.Null(tiles.TryGet(stale));
        Assert.Equal(png, File.ReadAllBytes(file));
    });

    [Fact]
    public Task Unwritable_cache_still_publishes_and_the_769th_image_evicts_the_unpromoted_tile() => fixture.Dispatch(async () =>
    {
        using var tree = new TempTree();
        tree.WriteText("unwritable", "This file prevents making the cache directory.");
        byte[] png = Png();
        var clock = new Clock();
        using var handler = new Immediate(png);
        await using (var denied = new StreetMapTiles(handler, tree.PathOf("unwritable"), clock))
        {
            StreetMapTile tile = new(1, 1, 1);
            denied.Want([tile]);
            await denied.WhenCurrentLoadsCompleteAsync();
            Assert.NotNull(denied.TryGet(tile));
        }
        using var cacheHandler = new Immediate(png);
        await using var tiles = new StreetMapTiles(cacheHandler, tree.PathOf("osm"), clock);
        StreetMapTile[] keys = Enumerable.Range(0, 769).Select(x => new StreetMapTile(10, x, 1)).ToArray();

        // Publish the two oldest in a controlled order, then fill the rest in parallel.
        tiles.Want([keys[0]]);
        await tiles.WhenCurrentLoadsCompleteAsync();
        tiles.Want([keys[1]]);
        await tiles.WhenCurrentLoadsCompleteAsync();
        int count = 2;
        var full = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tiles.TileLoaded += (_, _) =>
        {
            if (++count == 768) full.TrySetResult();
        };
        tiles.Want(keys[2..768]);
        await full.Task.WaitAsync(TestContext.Current.CancellationToken);
        Bitmap? retained = tiles.TryGet(keys[0]);
        Assert.NotNull(retained);
        tiles.Want([keys[^1]]);
        await tiles.WhenCurrentLoadsCompleteAsync();
        Assert.NotNull(tiles.TryGet(keys[^1]));
        Assert.Same(retained, tiles.TryGet(keys[0]));
        Assert.Null(tiles.TryGet(keys[1]));
        using var saved = new MemoryStream();
        retained.Save(saved);
        using SKBitmap? decoded = SKBitmap.Decode(saved.ToArray());
        Assert.NotNull(decoded);
        Assert.Equal(new SKColor(218, 41, 19), decoded.GetPixel(0, 0));
    });

    private static byte[] ProfiledPng()
    {
        using var profile = SKColorSpace.CreateSrgbLinear();
        using var bitmap = new SKBitmap(new SKImageInfo(1, 2, SKColorType.Bgra8888, SKAlphaType.Opaque, profile));
        byte[] pixel = [19, 41, 218, 255];
        for (int y = 0; y < bitmap.Height; y++)
            Marshal.Copy(pixel, 0, bitmap.GetPixels() + y * bitmap.RowBytes, pixel.Length);
        using SKData data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static byte[] Png()
    {
        using var bitmap = new SKBitmap(2, 2);
        bitmap.Erase(new SKColor(218, 41, 19));
        using SKData data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _utc = new(2025, 4, 5, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _utc;
        internal void Advance(TimeSpan by) => _utc += by;
    }

    private sealed class Request(HttpRequestMessage message)
    {
        internal TaskCompletionSource<HttpResponseMessage> Response { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Uri Uri { get; } = message.RequestUri!;
        internal string Agent { get; } = message.Headers.UserAgent.ToString();
        internal int X => int.Parse(Uri.Segments[2].TrimEnd('/'), System.Globalization.CultureInfo.InvariantCulture);
        internal void Reply(byte[] bytes) => Complete(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        internal void Fail() => Complete(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

        private void Complete(HttpResponseMessage response)
        {
            if (!Response.TrySetResult(response)) response.Dispose();
        }
    }

    private sealed class Requests : HttpMessageHandler
    {
        private readonly Channel<Request> _queue = Channel.CreateUnbounded<Request>();
        private readonly System.Collections.Concurrent.ConcurrentBag<Request> _issued = [];
        private volatile bool _released;
        private int _active, _peak;

        internal bool HasPending => _queue.Reader.TryPeek(out _);
        internal int Peak => Volatile.Read(ref _peak);
        internal Task<Request> NextAsync() => _queue.Reader.ReadAsync(TestContext.Current.CancellationToken)
            .AsTask().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        internal void ReleaseOutstanding()
        {
            _released = true;
            foreach (Request request in _issued) request.Fail();
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            int active = Interlocked.Increment(ref _active);
            int peak;
            do
            {
                peak = _peak;
            }
            while (active > peak && Interlocked.CompareExchange(ref _peak, active, peak) != peak);
            var call = new Request(request);
            _issued.Add(call);
            if (_released) call.Fail();
            _queue.Writer.TryWrite(call);
            try
            {
                return await call.Response.Task.ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }
    }

    private sealed class Immediate(byte[] png) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(png) });
    }
}
