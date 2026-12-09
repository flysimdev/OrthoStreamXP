using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Reflection;
using OrthoStreamXP.Scenery;
using OrthoStreamXP.Textures;

/// <summary>
/// What the streaming engine keeps in RAM once textures are built: 120 textures built ahead of X-Plane (load-ahead),
/// then 120 more opened, read level by level and closed as X-Plane does. It reports the texture levels the streamer
/// holds and the managed heap left after a full collection. The original code has no open/close notice and no
/// RamBytes property, so both are reached by reflection: the same program measures either version.
/// </summary>
internal static class RamScenario
{
    private const int Textures = 120;

    public static void Run(byte[] jpeg)
    {
        string root = Path.Join(Path.GetTempPath(), "osx-ram-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        Directory.CreateDirectory(Path.Join(root, "source"));
        try
        {
            using var tiles = new TileSource([new ImageryProvider("bench", "http://bench/{z}/{x}/{y}")], 32, handler: new AnyTileServer(jpeg))
            {
                Store = new TileStore(Path.Join(root, "base"), maxZoom: 12),
            };
            var plan = new TexturePlan(-2, TextureSizing.MaxSize); // 2048 px ZL16 textures from zoom 15: 2.8 MB of levels each
            var roots = new SceneryRoots(Path.Join(root, "source"), Path.Join(root, "cache"), null, plan);
            // The pool as the program sizes it: one full-size build's pictures (MountSession).
            var pool = new BuildBufferPool(TextureStreamer.BuildWeight(2048));
            using var streamer = new TextureStreamer(roots, new TextureBuilder(tiles, 4, pool), new ViewTracker(), new PagingModel(1830),
                new StreamingOptions(NearWaitSeconds: 60, MaxWaitSeconds: 60));
            FieldInfo ramField = typeof(TextureStreamer).GetField("_ramBytes", BindingFlags.NonPublic | BindingFlags.Instance)!;
            MethodInfo? opened = typeof(TextureStreamer).GetMethod("Opened"), closed = typeof(TextureStreamer).GetMethod("Closed");
            Console.WriteLine($"RAM scenario: {Textures} textures of 2048 px per phase; open/close notices {(opened is null ? "absent (original code)" : "present")}");
            Report("start", streamer, ramField, pool, tiles);

            // The tile cache's largest size while builds run (it is emptied when the last build ends).
            long peakTileCache = 0;
            using var sampling = new CancellationTokenSource();
            Task sampler = Task.Run(async () =>
            {
                while (!sampling.IsCancellationRequested)
                {
                    peakTileCache = Math.Max(peakTileCache, (long)TileCacheField.GetValue(tiles)!);
                    await Task.Delay(5).ConfigureAwait(false);
                }
            });
            var watch = Stopwatch.StartNew();
            var builds = new List<Task<bool>>();
            for (int i = 0; i < Textures; i++)
                builds.Add(streamer.Warm(TexturePath(i), 0, FetchPriority.Background)!);
            Task.WaitAll([.. builds]);
            Report($"after {Textures} built ahead ({watch.Elapsed.TotalSeconds:F1} s)", streamer, ramField, pool, tiles);

            watch.Restart();
            for (int i = Textures; i < 2 * Textures; i++)
            {
                StreamedTexture t = streamer.Get(TexturePath(i))!;
                opened?.Invoke(streamer, [t]);
                var cursor = new ReadCursor();
                // X-Plane reads the header chunk, then the levels from the smallest it wants to the largest.
                byte[] buffer = new byte[t.Layout.Length];
                streamer.Read(t, cursor, 0, buffer.AsSpan(0, 65_536));
                for (int mip = t.Layout.Levels - 1; mip >= 0; mip--)
                    streamer.Read(t, cursor, t.Layout.Offset(mip), buffer.AsSpan((int)t.Layout.Offset(mip), t.Layout.LengthOf(mip)));
                closed?.Invoke(streamer, [t]);
            }
            Report($"after {Textures} opened, read whole and closed ({watch.Elapsed.TotalSeconds:F1} s)", streamer, ramField, pool, tiles);
            sampling.Cancel();
            sampler.Wait();
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  tile cache at its largest while builds ran: {peakTileCache / 1048576.0:F1} MB (encoded tiles)"));
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
                // A file still open: left in the temp folder.
            }
        }
    }

    private static VirtualPath TexturePath(int i) =>
        VirtualPath.Of("textures", $"{21904 + (i / 12) * 16}_{35824 + (i % 12) * 16}_BI16.dds");

    private static readonly FieldInfo TileCacheField = typeof(TileSource).GetField("_cacheBytes", BindingFlags.NonPublic | BindingFlags.Instance)!;

    private static void Report(string stage, TextureStreamer streamer, FieldInfo ramField, BuildBufferPool pool, TileSource tiles)
    {
        long held = (long)ramField.GetValue(streamer)!, tileCache = (long)TileCacheField.GetValue(tiles)!;
        long heap = GC.GetTotalMemory(forceFullCollection: true);
        using var self = Process.GetCurrentProcess();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  {stage,-52} levels held {held / 1048576.0,6:F1} MB  tile cache {tileCache / 1048576.0,5:F1} MB  pool kept {pool.KeptBytes / 1048576.0,5:F1} MB  heap after GC {heap / 1048576.0,6:F1} MB  private {self.PrivateMemorySize64 / 1048576,4} MB"));
    }

    /// <summary>Answers every tile request with the same JPEG.</summary>
    private sealed class AnyTileServer(byte[] jpeg) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(jpeg) });
    }
}
