using System.Runtime.ExceptionServices;
using OrthoStreamXP.Scenery;
using OrthoStreamXP.Setup;
using OrthoStreamXP.Textures;
using OrthoStreamXP.Tuning;

namespace OrthoStreamXP;

/// <summary>
/// What one mounted package has of its own: the cache overlay, the build scheduler (or with streaming, the
/// streamer and its load-ahead), the catalog of its loaded textures, load-ahead and the filesystem mount. The
/// downloader and encoder are shared.
/// </summary>
internal sealed class PackageMount : IDisposable
{
    private readonly ISceneryMountHost _host;

    public PackageMount(PackagePlan plan, SceneryRoots roots, TextureBuilder? builder, TextureOptions textureOptions,
        bool trackAircraft, bool loadAhead, bool lazyTerrainListing, TerrainDecals decals, TextureStreamer? streamer, ViewTracker view, ReadLog? readLog,
        SeasonClock? seasons, AreaUsage? usage, SceneryLoads loads, ushort[]? colours, NightTextures? night, IMountDriver driver)
    {
        Plan = plan;
        Streamer = streamer;
        try
        {
            Scheduler = builder is null || streamer is not null ? null : new TextureScheduler(roots, builder, textureOptions);
            Catalog = builder is not null && (trackAircraft || loadAhead) ? new TextureCatalog() : null;
            if (streamer is not null)
            {
                // The flight-path prefetch goes through the warmer too, so detailed builds stay limited.
                Warmer = Catalog is null ? null : new MipWarmer(Catalog, streamer, view, textureOptions.DdsBuildWorkers, warmLoadedScenery: loadAhead);
                // The scenery tiles on the way get the level X-Plane reads when it loads them, before it does.
                Upcoming = Warmer is null || !loadAhead || !trackAircraft ? null : new UpcomingScenery(roots.Source, view, loads, Warmer, night);
            }
            else
            {
                // Two builds queued per worker keep every worker busy; the rest wait in load-ahead's own priority order.
                LoadAhead = Catalog is null || !loadAhead ? null : new LoadAheadPrefetcher(Catalog, Scheduler!, roots, textureOptions.DdsBuildWorkers * 2);
            }
            Overlay = new SceneryOverlay(roots, Scheduler, lazyTerrainListing, Catalog, streamer, decals, night);
            _host = driver.Create(new SceneryFileOperations(Overlay, readLog, plan.Name, seasons, usage, loads, colours), "OrthoStreamXP");
        }
        catch (Exception startError)
        {
            try { DisposeWork(); }
            catch (Exception cleanupError) { startError.Data["Package cleanup"] = cleanupError; }
            throw;
        }
    }

    public PackagePlan Plan { get; }
    public TextureScheduler? Scheduler { get; }
    public TextureStreamer? Streamer { get; }
    public TextureCatalog? Catalog { get; }
    public LoadAheadPrefetcher? LoadAhead { get; }
    public MipWarmer? Warmer { get; }
    public UpcomingScenery? Upcoming { get; }
    public SceneryOverlay Overlay { get; }

    public Task Completion => _host.Completion;

    public void Mount(int fileSystemThreads) => _host.Mount(Plan.Mountpoint, fileSystemThreads);

    public void Unmount() => _host.Unmount();

    public void Dispose()
    {
        _host.Dispose();
        DisposeWork();
    }

    private void DisposeWork()
    {
        Exception? failure = null;
        IDisposable?[] resources = [LoadAhead, Upcoming, Warmer, Scheduler, Streamer];
        foreach (IDisposable? resource in resources)
        {
            try { resource?.Dispose(); }
            catch (Exception ex)
            {
                if (failure is null) failure = ex;
                else Log.Error("Additional error while releasing a scenery package", ex);
            }
        }
        if (failure is not null) ExceptionDispatchInfo.Throw(failure);
    }
}
