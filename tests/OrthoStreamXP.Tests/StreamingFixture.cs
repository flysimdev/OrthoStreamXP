using OrthoStreamXP.Scenery;
using OrthoStreamXP.Textures;

namespace OrthoStreamXP.Tests;

internal sealed record StreamingFixture(FakeTileServer Server, TileSource Tiles, SceneryRoots Roots,
    TextureBuilder Builder, ViewTracker View, TextureStreamer Streamer)
{
    internal static StreamingFixture Create(TempTree tree, List<IDisposable> disposables,
        int level = -3, double maxWait = 0.2, Func<int, TimeSpan>? delay = null, StreamingFixture? sharing = null, int detailedBuilds = 16,
        long buildTiles = TextureStreamer.DefaultBuildTiles, Func<Uri, Task?>? hold = null, Daylight? nightPause = null,
        ReadLog? readLog = null, AltitudeDetail? altitude = null, TextureResolution? resolution = null)
    {
        FakeTileServer server = sharing?.Server ?? new FakeTileServer(delay: delay, hold: hold);
        TileSource tiles = sharing?.Tiles ?? new TileSource("test", FakeTileServer.Template, 32, handler: server)
        {
            // Keep a zoom 12 base so small fixtures still have distinct near, middle and far bands.
            Store = new TileStore(tree.PathOf("base"), maxZoom: 12),
        };
        if (sharing is null) disposables.Add(tiles);
        var plan = new TexturePlan(level, TextureSizing.MaxSize) { Resolution = resolution ?? TextureResolution.Full };
        var roots = new SceneryRoots(tree.PathOf("source"), tree.PathOf("cache"), null, plan);
        Directory.CreateDirectory(roots.Source);
        var builder = new TextureBuilder(tiles, 2);
        var view = new ViewTracker();
        long buildMemory = detailedBuilds * TextureStreamer.BuildWeight(plan.SizeFor(16));
        var streamer = new TextureStreamer(roots, builder, view, new PagingModel(1830),
            new StreamingOptions(NearWaitSeconds: 20, MaxWaitSeconds: maxWait, BuildMemoryBytes: buildMemory, BuildTiles: buildTiles),
            nightPause, readLog, "Test package", altitude);
        disposables.Add(streamer);
        return new StreamingFixture(server, tiles, roots, builder, view, streamer);
    }

    public void FlyPast(StreamedTexture texture) =>
        View.Update(new CameraReport(texture.Lat - 3, texture.Lon, 300, null, new Motion(60, 0), false, DateTime.UtcNow));
}
