using Fsp;
using OrthoStreamXP.Scenery;
using OrthoStreamXP.Setup;
using OrthoStreamXP.Textures;
using OrthoStreamXP.Tuning;

namespace OrthoStreamXP;

/// <summary>
/// A running mount: every package of <see cref="MountSettings"/> mounted with its cache overlay, build
/// scheduler and load-ahead, the shared downloader and encoder, and the aircraft position listener.
/// </summary>
internal sealed class MountSession : IDisposable
{
    private readonly MountSettings _settings;
    private readonly List<PackageMount> _mounts = [];
    private readonly CancellationTokenSource _summaries = new();
    private readonly ViewTracker _view = new();
    /// <summary>Where the sun is in X-Plane: offered by the position listener, read by the streaming to skip the photos at night.</summary>
    private readonly Daylight _daylight;
    private readonly FlightRecorder _recorder = new();
    private readonly CpuMeter _cpu = new();
    private BuildBufferPool? _buffers;
    private MemoryPressureMonitor? _memory;
    private readonly SceneryLoads _loads;
    private readonly List<ReportSample> _timeline = [];
    private readonly DateTime _startedUtc = DateTime.UtcNow;
    private AreaUsage? _usage;
    private GraphicsMemoryMeter? _graphics;
    private TileSource? _tiles;
    private readonly Dictionary<(string Provider, int? WaybackRelease), TextureBuilder> _replacementBuilders = [];
    private TextureBuilder? _referenceBuilder;
    private AircraftPositionListener? _listener;
    private ReadLog? _readLog;
    private SeasonClock? _seasons;
    /// <summary>The satellite record the grass and fields are coloured by, with season = satellite.</summary>
    private ObservedSeasons? _observed;
    /// <summary>The night textures' painting, shared by every package.</summary>
    private NightPainting? _nightPainting;
    private Task? _summaryLoop, _sampleLoop;
    /// <summary>The packages scenery_packs.ini had no entry for at the start: taken out again when this stops, as their folders go with it.</summary>
    private IReadOnlyList<string> _addedToSceneryPacks = [];
    private bool _stopped;

    private MountSession(MountSettings settings)
    {
        _settings = settings;
        _loads = new SceneryLoads(_view);
        _daylight = new Daylight(-settings.SkipPhotosSunBelow);
    }

    public MountSettings Settings => _settings;

    /// <summary>The flight tuning's review, once the session has stopped.</summary>
    public FlightReview? Review { get; private set; }

    /// <summary>The flight report, once the session has stopped (null when X-Plane never sent a position).</summary>
    public FlightReport? Report { get; private set; }

    /// <summary>
    /// Mounts every package and starts building. On failure everything already mounted is unmounted again
    /// before the exception is passed on.
    /// </summary>
    public static MountSession Start(MountSettings settings)
    {
        var session = new MountSession(settings);
        try
        {
            session.StartAll();
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    private void StartAll()
    {
        MountSettings s = _settings;
        foreach (string folder in s.NotPackages) Log.Info($"Skipping {folder}: not a scenery package (it has no Earth nav data folder)");
        Log.Info($"Textures at level-change {s.Textures.LevelChange}: {s.Textures.Describe()}; cached in {s.PlanCache}");
        if (s.IgnoredTextureQuality is { } quality)
            Log.Info($"texture-quality = {quality} in the settings is no longer used: the texture size follows the level ({s.Textures.Describe()} at level {s.Textures.LevelChange})");
        Directory.CreateDirectory(s.PlanCache);

        // Builds await downloads and run CPU work on the pool; keep enough threads ready for bursts.
        ThreadPool.GetMinThreads(out int minWorkers, out int minIo);
        ThreadPool.SetMinThreads(Math.Max(minWorkers, 64), Math.Max(minIo, 64));

        if (AtomicFile.DeleteStalePartials(s.PlanCache) is > 0 and var stale)
            Log.Info($"Removed {stale} unfinished file(s) left in the cache by an interrupted run");
        _usage = AreaUsage.Load(s.Cache);
        // Before the mount: no file of the cache is open yet.
        TrimCache();

        bool streaming = s.MipStreaming && s.Providers is not null;
        // The low-zoom base far scenery is drawn from: shared by every setup and package, kept when a setup is deleted.
        TileStore? store = streaming && s.Providers![0].Name != ImageryProvider.Synthetic
            ? new TileStore(TileStore.FolderFor(s.Cache, s.ImageryCacheKey)) : null;
        _tiles = s.Providers is null ? null : new TileSource(s.Providers, s.DownloadWorkers, s.DownloadTimeout, s.DownloadAttempts) { Store = store };
        // Builds run within two budgets, each counted at its own size: --build-memory for the pictures they hold while their
        // tiles arrive (74 MB at 4096 px; the small levels far scenery needs almost nothing), and --build-tiles for what
        // they download, so finer imagery (4096 tiles for a ZL16 texture at zoom 18) does not fill the connection.
        long buildMemory = (long)s.BuildMemoryMb << 20;
        int largest = Math.Max(s.Textures.SizeFor(16), s.Textures.SizeFor(18));
        // Between builds the pool keeps the pictures of one full-size build for the next (295 MB at 8192 px); more builds
        // at once take new ones, given back to the garbage collector when they end. Keeping the whole build memory held
        // up to 1 GB idle that X-Plane could have used.
        _buffers = new BuildBufferPool(Math.Min(buildMemory, TextureStreamer.PooledBytes(largest)));
        // One downloader and one encoder for all packages: the tile downloads and the CPU limits are shared.
        TextureBuilder? builder = _tiles is null ? null : new TextureBuilder(_tiles, s.EncoderWorkers, _buffers)
        {
            Replacements = ImageryReplacements.Load(s.Cache),
            ManualImagery = s.ManualImagery,
            ReplacementBuilder = GetReplacementBuilder,
            ReferenceBuilder = GetReferenceBuilder,
            AutomaticImageryRepair = s.AutomaticImageryRepair,
        };
        if (builder is not null && !streaming) RefreshReplacedTextures(builder).GetAwaiter().GetResult();
        var textureOptions = new TextureOptions(_tiles?.Provider ?? "", s.Textures, s.DdsBuildWorkers, s.Background, s.ProvisionalLod, s.ProvisionalWait);
        var model = new PagingModel(s.PagingK);
        long fullTiles = TextureStreamer.BuildTiles(new TextureName(0, 0, "BI", 16), s.Textures.FetchZoom(16));
        long fullAtOnce = Math.Max(1, Math.Min(buildMemory / TextureStreamer.BuildWeight(largest), s.BuildTiles / fullTiles));
        long aheadAtOnce = Math.Max(1, Math.Min(fullAtOnce, TextureStreamer.AheadTiles(s.BuildTiles) / fullTiles));
        var streamingOptions = new StreamingOptions(s.NearWait, s.MaxWait, BuildMemoryBytes: buildMemory, BuildTiles: s.BuildTiles);

        if (_tiles is not null)
            Log.Info($"Texture generation: BC1 encoder={Dds.Encoder}, provider={_tiles.Provider}{(s.Providers!.Count > 1 ? " (tried in this order)" : "")}, DDS build workers={s.DdsBuildWorkers}{(s.Packages.Count > 1 ? " per package" : "")}, " +
                     $"download workers={_tiles.DownloadWorkers} (timeout {s.DownloadTimeout:0.#}s x {s.DownloadAttempts} attempts), encoder CPU workers={Math.Clamp(s.EncoderWorkers, 1, 16)}, " +
                     (streaming ? "mip streaming on" : $"mip streaming off, background={s.Background}"));
        if (streaming)
            Log.Info($"Mip streaming: X-Plane's reads of near and middle scenery wait up to {s.NearWait:0.#} s while a flight starts, up to {s.MaxWait:0.#} s in flight " +
                     $"before a stand-in; builds within {s.BuildMemoryMb} MB and {s.BuildTiles} tiles: {fullAtOnce} full-size ZL16 ({largest} px, {fullTiles} tiles each), {aheadAtOnce} of them ahead of X-Plane, or up to {TextureStreamer.DefaultMaxBuilds} smaller at once; paging k={(s.PagingK is { } k ? $"{k:F0}" : $"auto (until X-Plane sends its screen: {PagingModel.DefaultK:F0})")}; " +
                     (store is null ? "no low-zoom base (synthetic imagery)" : $"low-zoom base (zoom {store.MaxZoom} and coarser) in {store.Root}"));
        if (s.ReadLog) _readLog = ReadLog.Start(AppPaths.Logs);
        if (s.Seasons.On && s.Providers is not null)
        {
            _observed = s.Seasons.Choice == SeasonChoice.Satellite ? StartSatelliteSeasons(s) : null;
            _seasons = new SeasonClock(s.Seasons, Path.Join(AppPaths.History, SeasonClock.DayFileName), _observed, s.Exposure);
            Log.Step($"Seasons: on at {s.Seasons.Strength:P0}, " +
                     (!s.Seasons.FollowsDate ? $"set to {s.Seasons.Choice} everywhere"
                         : $"by X-Plane's date (until it sends one: {SeasonClock.Describe(_seasons.Day)})" +
                           (_observed is null ? "" : ", grass and fields by each place's satellite record")));
        }
        // The photos' colours with the seasons off: the contrast always, and the exposure.
        ushort[] colours = PhotoColours.TableFor(SeasonState.Summer, s.Exposure);
        Log.Info($"Photos: sharpness {Sharpening.AreaStrength:P0} (areas) / {Sharpening.AirportStrength:P0} (airports) as textures are built, contrast {Contrast.Strength:P0} as X-Plane reads them");
        if (Exposure.Percent(s.Exposure) < Exposure.Full) Log.Step($"Exposure: {s.Exposure:0} %; the photos are darkened as X-Plane reads them");
        if (s.TextureStore is not null) Log.Info($"Lazy local DDS store: {s.TextureStore}");
        if (s.LazyTerrainListing)
            Log.Info("Terrain directory listing is lazy; DSF-referenced definitions remain available by direct path");
        // X-Plane's own folder holds the decal libraries; with a plain mountpoint there is none.
        var decals = new TerrainDecals(Path.GetDirectoryName(s.CustomScenery), s.GroundDetail);
        Log.Info(s.GroundDetail switch
        {
            0 => "Ground detail: 0 %; X-Plane's grass and dirt decals are left out of the photo terrain (the packages are not changed)",
            TerrainDecals.Full => "Ground detail: 100 %; X-Plane draws its grass and dirt decals over the photos as the packages define",
            _ => $"Ground detail: {s.GroundDetail} %; X-Plane's grass and dirt decals are faded over the photos (the packages are not changed)",
        });
        NightPainting? nightPainting = s.NightLights ? StartNightLights(s) : null;
        Daylight? nightPause = s.SkipPhotosAtNight ? SkipPhotosAtNight(s, streaming) : null;
        AltitudeDetail? altitude = s.Dynamic is { } dynamic ? DynamicQuality(s, dynamic, streaming) : null;

        foreach (PackagePlan package in s.Packages)
        {
            var roots = new SceneryRoots(package.Source, package.Cache, s.TextureStore, s.Textures);
            TerrainDefinitions.RemoveCachedCopies(package.Cache);
            if (NightTextures.RemoveOldFiles(package.Cache) is > 0 and var oldNights)
                Log.Info($"Removed {oldNights} night textures an earlier version kept whole; they are painted again, keeping only what X-Plane reads");
            roots.RenameToCacheNames();
            _mounts.Add(new PackageMount(package, roots, builder, textureOptions, s.TrackAircraft, s.LoadAhead, s.LazyTerrainListing, decals,
                streaming ? new TextureStreamer(roots, builder!, _view, model, streamingOptions, nightPause, _readLog, package.Name, altitude) : null, _view, _readLog, _seasons, _usage, _loads, colours,
                nightPainting is null ? null : new NightTextures(package.Cache, s.Textures.SizeFor, nightPainting)));
            Log.Info($"Package {package.Name}: read-only from {package.Source}, cache overlay {package.Cache}, mounted at {package.Mountpoint}");
        }
        // When Windows runs short (X-Plane loading scenery): the kept build pictures are let go at once, not after their
        // minute, and the builds ahead of X-Plane run fewer at a time, while its own reads go on as ever. The first check
        // is an interval away, so the handler is in place before it.
        _memory = new MemoryPressureMonitor(_buffers);
        TextureStreamer[] streamers = [.. _mounts.Select(m => m.Streamer).OfType<TextureStreamer>()];
        foreach (TextureStreamer streamer in streamers) _memory.AddRelease(streamer.ReleaseUnused);
        if (_tiles is { } tileSource) _memory.AddRelease(() => tileSource.TrimCache());
        _memory.Changed += level =>
        {
            int? ahead = MemoryPressureMonitor.AheadBuildsAt(level);
            foreach (TextureStreamer streamer in streamers) streamer.HoldAhead(ahead);
        };
        PrefetchTarget[] targets = [.. _mounts.Where(m => m.Catalog is not null)
            .Select(m => new PrefetchTarget(m.Catalog!, m.Warmer is { } warmer ? warmer.Prefetch : m.Scheduler!.Prefetch))];
        if (s.TrackAircraft && targets.Length > 0)
        {
            Action<double, double>? onPosition = null;
            foreach (PackageMount mount in _mounts)
                if (mount.LoadAhead is { } prefetcher) onPosition += prefetcher.OnAircraftPosition;
            if (_observed is { } observed) onPosition += observed.Prepare;
            SeasonClock? seasons = _seasons;
            ReadLog? readLog = _readLog;
            TileSource? tiles = _tiles;
            _listener = new AircraftPositionListener(targets, s.Position, onPosition,
                camera =>
                {
                    _view.Update(camera);
                    altitude?.Offer(camera);
                    readLog?.Camera(camera, tiles?.TilesDownloaded, tiles?.BytesDownloaded);
                },
                streaming ? model.UseScreen : null,
                seasons is null ? null : day =>
                {
                    if (seasons.OfferDate(day, _view.Starting)) ReloadForTheDate(day);
                }, _daylight);
        }

        if (s.CustomScenery is not null && s.UpdateSceneryPacks)
        {
            bool changed = SceneryPacks.MoveToEnd(s.CustomScenery, [.. s.Packages.Select(p => p.Name)], out _addedToSceneryPacks);
            Log.Info(changed
                ? $"Moved {string.Join(", ", s.Packages.Select(p => p.Name))} to the end of {Path.Join(s.CustomScenery, SceneryPacks.FileName)} (previous file kept as {SceneryPacks.FileName}.bak)"
                : $"{SceneryPacks.FileName} already lists {string.Join(", ", s.Packages.Select(p => p.Name))} at the end");
        }

        if (_tiles is not null) _ = Task.Run(_tiles.WarmUpAsync);
        foreach (PackageMount mount in _mounts) mount.Mount(s.FileSystemThreads);
        Log.Step($"OrthoStreamXP is running: {string.Join(", ", _mounts.Select(m => m.Plan.Name))} shown to X-Plane at {QualityName(s)}");
        Log.Info($"Mounted {(_mounts.Count == 1 ? "1 package" : $"{_mounts.Count} packages")} ({s.FileSystemThreads} file-system threads each).");
        foreach (PackageMount mount in _mounts)
        {
            mount.LoadAhead?.Start();
            mount.Warmer?.Start();
        }
        _listener?.Start();
        _summaryLoop = LogSummariesAsync(_summaries.Token);
        _sampleLoop = SampleAsync(_summaries.Token);
    }

    /// <summary>The live numbers of every package together.</summary>
    public MountStatus Status()
    {
        long Sum(RequestOutcome outcome) => _mounts.Sum(m => m.Overlay.RequestStats.Count(outcome));
        return new MountStatus
        {
            Packages = _settings.Packages,
            Requested = _mounts.Sum(m => m.Overlay.RequestStats.Total),
            ReadyByPrefetch = Sum(RequestOutcome.ReadyByPrefetch),
            ReadyInCache = Sum(RequestOutcome.ReadyInCache),
            WaitedForPrefetch = Sum(RequestOutcome.WaitedForPrefetch),
            BuiltOnRequest = Sum(RequestOutcome.BuiltOnRequest),
            Provisional = Sum(RequestOutcome.Provisional),
            Unavailable = Sum(RequestOutcome.Unavailable),
            StreamedReads = _mounts.Sum(m => m.Streamer?.Reads ?? 0),
            RealReads = _mounts.Sum(m => m.Streamer?.RealReads ?? 0),
            Building = _mounts.Sum(m => m.Scheduler?.PendingCount ?? m.Streamer?.Building ?? 0),
            TilesDownloaded = _tiles?.TilesDownloaded ?? 0,
            BytesDownloaded = _tiles?.BytesDownloaded ?? 0,
            FailedTiles = _tiles?.FailedTiles ?? 0,
            Aircraft = _listener?.Latest,
        };
    }

    /// <summary>
    /// Unmounts, logs each package's summary and waits for the builds still running.
    /// </summary>
    /// <param name="hurry">Windows is about to end the process (window closed, shutdown): wait at most 2 s for builds.</param>
    public async Task StopAsync(bool hurry = false) => await StopAsync(hurry, summaries: true).ConfigureAwait(false);

    private async Task StopAsync(bool hurry, bool summaries)
    {
        if (_stopped) return;
        _stopped = true;
        await _summaries.CancelAsync().ConfigureAwait(false);
        foreach (PackageMount mount in _mounts) mount.Unmount();
        RemoveAddedSceneryPacks();
        _listener?.Stop();
        foreach (PackageMount mount in _mounts)
        {
            mount.LoadAhead?.Stop();
            mount.Warmer?.Stop();
        }
        if (summaries)
        {
            foreach (PackageMount mount in _mounts)
            {
                string label = Label(mount);
                var (terrainCount, textureCount) = mount.Overlay.RequestCounts();
                Log.Info($"{label}X-Plane request summary: {terrainCount} unique .ter definitions, {textureCount} unique DDS textures");
                if (mount.Overlay.PrefetchSummary() is { } summary) Log.Info(label + summary);
                if (mount.Overlay.Night is { } night && night.Counts is var (painted, dark, time, kept) && painted + dark > 0)
                    Log.Info($"{label}Night lights: {painted} paintings in {time.TotalSeconds:F1} s ({kept / 1048576.0:F0} MB written to the cache, compressed), {dark} places without lights");
            }
            Log.Info(LoadSummary());
            if (_seasons?.Summary() is { } seasons) Log.Info(seasons);
            ReviewFlight();
            ReportFlight();
        }
        _usage?.Save();
        // The summaries go to disk before the wait for running builds: a closing window gives only a few seconds.
        Log.Flush(TimeSpan.FromSeconds(1));
        Task[] shutdowns = [.. _mounts.Select(m => m.Scheduler?.ShutdownAsync() ?? m.Streamer?.ShutdownAsync()).OfType<Task>()];
        if (shutdowns.Length > 0)
        {
            Task finished = Task.WhenAll(shutdowns);
            if (hurry && await Task.WhenAny(finished, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false) != finished)
                Log.Info("Closing: textures still being built are left unfinished (cleaned up at the next start)");
            else
                await finished.ConfigureAwait(false);
        }
        foreach (Task? loop in new[] { _summaryLoop, _sampleLoop })
        {
            if (loop is null) continue;
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Stopped.
            }
        }
        _listener?.Dispose();
        _memory?.Dispose();
        foreach (PackageMount mount in _mounts) mount.Dispose();
        _nightPainting?.Dispose();
        _observed?.Dispose();
        _tiles?.Dispose();
        foreach (TextureBuilder builder in _replacementBuilders.Values) builder.Source.Dispose();
        _referenceBuilder?.Source.Dispose();
        _readLog?.Dispose();
        _summaries.Dispose();
        // Every file is closed now: the cache can be kept within its limit.
        if (summaries && !hurry) TrimCache();
    }

    /// <summary>
    /// The night lights' painting: the roads and railways of OrthoLife_Roads, else X-Plane's from the overlay packages,
    /// and how many paintings run at once.
    /// </summary>
    private NightPainting StartNightLights(MountSettings s)
    {
        var roads = new RoadNetworks(RoadNetworks.FindRoadPackages(s.Packages, s.CustomScenery));
        if (roads.Packages.Count > 0)
            Log.Step($"Night lights: on; towns are lit along the roads and railways of {string.Join(", ", roads.Packages.Select(Path.GetFileName))}, the first that has a tile");
        else
            Log.Warning("Night lights: on, but no overlay package with X-Plane's roads was found (install a region on the Packages page); the photo tiles stay dark at night");
        return _nightPainting = new NightPainting(new NightPainter(roads), Math.Clamp(Environment.ProcessorCount / 4, 1, 4));
    }

    /// <summary>
    /// X-Plane's date came after it had read the scenery for another one (the last flight's): asks X-Plane to load the
    /// scenery again, so the area already loaded shows the season of its date too.
    /// </summary>
    private void ReloadForTheDate(int day)
    {
        if (_listener?.SendCommand(XPlaneUdp.ReloadSceneryCommand) != true) return;
        Log.Step($"Seasons: the scenery X-Plane had already loaded was coloured for the last flight's date; X-Plane is asked to reload it for {SeasonClock.Describe(day)}");
    }

    /// <summary>
    /// The satellite record the grass and fields are coloured by: NASA's monthly vegetation index, kept in the low-zoom base folder;
    /// null with synthetic imagery (tests), which never goes online.
    /// </summary>
    private static ObservedSeasons? StartSatelliteSeasons(MountSettings s)
    {
        if (s.Providers![0].Name == ImageryProvider.Synthetic)
        {
            Log.Info("Seasons: synthetic imagery; the season goes by the calendar, without the satellite record");
            return null;
        }
        var source = new VegetationSource(Path.Join(s.Cache, TileStore.FolderName, VegetationSource.FolderName), TimeProvider.System);
        source.RemoveOldMonths();
        IReadOnlyList<DateOnly> year = source.Year();
        Log.Info($"Seasons: satellite record from NASA GIBS ({VegetationSource.Layer}), {year[0]:MMMM yyyy} to {year[^1]:MMMM yyyy}, kept in {source.Folder}");
        return new ObservedSeasons(source, ObservedSeasonsWait);
    }

    /// <summary>How long the first texture of an area waits for its satellite record (once an area, about 2 MB).</summary>
    private static readonly TimeSpan ObservedSeasonsWait = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The sun the streaming follows to skip the photos at night, or null when it cannot: the photos are built whole
    /// without mip streaming, and without the aircraft's position X-Plane is never asked where the sun is.
    /// </summary>
    private Daylight? SkipPhotosAtNight(MountSettings s, bool streaming)
    {
        if (!streaming)
        {
            Log.Warning("Skip the photos at night needs mip streaming; the photos stream at night too in this run");
            return null;
        }
        if (!s.TrackAircraft)
        {
            Log.Warning("Skip the photos at night needs the aircraft's position from X-Plane (track-aircraft); the photos stream at night too in this run");
            return null;
        }
        Log.Step($"Skip the photos at night: on; while the sun in X-Plane is more than {s.SkipPhotosSunBelow:0.#}° below the horizon, " +
                 "the ground is drawn from the low-zoom base and no detailed photos are downloaded");
        return _daylight;
    }

    /// <summary>
    /// Dynamic quality's steps, or null when it cannot work: the photos are built whole without mip streaming, and
    /// without the aircraft's position the height is unknown.
    /// </summary>
    private static AltitudeDetail? DynamicQuality(MountSettings s, DynamicOptions dynamic, bool streaming)
    {
        if (!streaming)
        {
            Log.Warning("Dynamic quality needs mip streaming; the photos stream at full detail at every height in this run");
            return null;
        }
        if (!s.TrackAircraft)
        {
            Log.Warning("Dynamic quality needs the aircraft's position from X-Plane (track-aircraft); the photos stream at full detail at every height in this run");
            return null;
        }
        IReadOnlyList<DetailTier> tiers = dynamic.TiersBelow(s.Textures);
        string full = QualityPreset.ForLevel(s.Textures.LevelChange)?.Name ?? "full detail";
        if (tiers.Count == 0)
        {
            Log.Warning($"Dynamic quality: on, but {full} is no sharper than its steps; the photos stream as they are at every height");
            return null;
        }
        Log.Step($"Dynamic quality: on; {full} near the ground, " +
                 string.Join(", ", tiers.Select(t => $"{t.Name} from {t.AboveFt:N0} ft")) +
                 $" above the ground (in a descent, the height {AltitudeDetail.Lookahead.TotalMinutes:0} minutes ahead counts)");
        return new AltitudeDetail(tiers, full);
    }

    /// <summary>"Extra quality", "Dynamic quality from Ultra": the quality in the words of the window.</summary>
    private static string QualityName(MountSettings s) =>
        (QualityPreset.Current(s.Textures.LevelChange, s.Dynamic is not null) is { } preset
            ? preset.IsDynamic ? $"{preset.Name} quality from {preset.DynamicBase!.Name}" : $"{preset.Name} quality"
            : $"level {s.Textures.LevelChange:+0;-0;0}")
        + (s.Textures.Resolution.IsFull ? "" : $", {s.Textures.Resolution.Label} resolution");

    public static async Task DeepCorrectAsync(MountSettings settings, IReadOnlySet<AreaName> areas, IProgress<string> progress)
        => await RebuildImageryAsync(settings, areas, null, deep: true, progress).ConfigureAwait(false);

    public static async IAsyncEnumerable<ImageryPreviewResult> PrepareImageryPreviewAsync(
        MountSettings settings, ImageryReplacements rules, IReadOnlyList<CachedImageryTexture> textures,
        IReadOnlySet<TextureName> editing, bool entireArea,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (settings.Providers is null) throw new InvalidOperationException("Set an imagery provider first.");
        var session = new MountSession(settings);
        using var source = new TileSource(settings.Providers, settings.DownloadWorkers, settings.DownloadTimeout, settings.DownloadAttempts);
        var builder = new TextureBuilder(source, settings.EncoderWorkers)
        {
            Replacements = rules,
            ManualImagery = settings.ManualImagery,
            ReplacementBuilder = session.GetReplacementBuilder,
            ReferenceBuilder = session.GetReferenceBuilder,
            AutomaticImageryRepair = settings.AutomaticImageryRepair,
            PersistCloudRecipes = false,
        };
        try
        {
            using var sharedTiles = source.BeginBuild();
            foreach (var batch in textures.Chunk(3))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var pending = batch.Select(PrepareAsync).ToList();
                try
                {
                    while (pending.Count > 0)
                    {
                        var ready = await Task.WhenAny(pending).ConfigureAwait(false);
                        pending.Remove(ready);
                        cancellationToken.ThrowIfCancellationRequested();
                        yield return await ready.ConfigureAwait(false);
                    }
                }
                finally { await Task.WhenAll(pending).ConfigureAwait(false); }
            }
        }
        finally
        {
            foreach (var alternate in session._replacementBuilders.Values) alternate.Source.Dispose();
            session._referenceBuilder?.Source.Dispose();
            session._summaries.Dispose();
        }

        async Task<ImageryPreviewResult> PrepareAsync(CachedImageryTexture texture)
        {
            try
            {
                int size = Math.Min(512, texture.Size);
                var image = await builder.PreparePreviewAsync(texture.Name, texture.SourceZoom, size, texture.Size,
                    editing, entireArea, new FetchTicket(FetchPriority.Background), new TileStats()).ConfigureAwait(false);
                return new(texture.Name, image);
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException or TaskCanceledException or InvalidDataException)
            {
                Log.Detail($"Could not prepare preview for {texture.Name.Stem}: {ex.Message}");
                return new(texture.Name, null, ex.Message);
            }
        }
    }

    public static async Task<int> RebuildImageryAsync(MountSettings settings, IReadOnlySet<AreaName> areas,
        IReadOnlySet<TextureName>? textures, bool deep, IProgress<string> progress, bool selectedRepair = false)
    {
        if (settings.Providers is null) throw new InvalidOperationException("Set an imagery provider first.");
        var session = new MountSession(settings);
        using var source = new TileSource(settings.Providers, settings.DownloadWorkers, settings.DownloadTimeout, settings.DownloadAttempts)
        {
            Store = new TileStore(TileStore.FolderFor(settings.Cache, settings.ImageryCacheKey)),
        };
        using var sharedTiles = source.BeginBuild();
        try
        {
            var builder = new TextureBuilder(source, settings.EncoderWorkers)
            {
                Replacements = ImageryReplacements.Load(settings.Cache),
                ManualImagery = settings.ManualImagery,
                ReplacementBuilder = session.GetReplacementBuilder,
                ReferenceBuilder = session.GetReferenceBuilder,
                DeepRepair = deep,
                RepairWithSelectedOnly = selectedRepair,
                AutomaticImageryRepair = deep || settings.AutomaticImageryRepair,
            };
            return await session.RefreshReplacedTextures(builder, areas, progress, textures).ConfigureAwait(false);
        }
        finally
        {
            foreach (var alternate in session._replacementBuilders.Values) alternate.Source.Dispose();
            session._referenceBuilder?.Source.Dispose();
            session._summaries.Dispose();
        }
    }

    private async Task<int> RefreshReplacedTextures(TextureBuilder builder, IReadOnlySet<AreaName>? areas = null,
        IProgress<string>? progress = null, IReadOnlySet<TextureName>? textures = null)
    {
        ImageryReplacements rules = builder.Replacements!;
        if (areas is null && !rules.HasSavedRules && builder.ManualImagery?.HasApplied != true) return 0;
        string active = Path.TrimEndingDirectorySeparator(_settings.PlanCache) + Path.DirectorySeparatorChar;
        var files = CacheAreas.ReplaceableTextures(_settings.Cache, _settings.ImageryCacheKey)
            .Where(item => builder.DeepRepair && textures is null || item.Path.StartsWith(active, StringComparison.OrdinalIgnoreCase))
            .Where(item => areas is not { Count: > 0 } || areas.Contains(AreaName.Of(item.Name)))
            .Where(item => textures is null || textures.Contains(item.Name with { Code = TextureName.CacheCode }))
            .GroupBy(item => (PackageCache(item.Path, item.Mip), item.Name with { Code = TextureName.CacheCode }))
            .Select(group => group.MinBy(item => item.Mip))
            .ToArray();
        int completed = 0, updated = 0, workers = Math.Clamp(_settings.DownloadWorkers / 8, 2, 4);
        progress?.Report(builder.DeepRepair ? $"Checking {files.Length} cached textures…" : $"Preparing {files.Length} cached textures…");
        var budget = new WeightedPriorityGate((long)_settings.BuildMemoryMb << 20, workers);
        await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = workers }, async (item, stop) =>
        {
            stop.ThrowIfCancellationRequested();
            await RefreshAsync(item.Path, item.Name, item.Plan, item.Mip).ConfigureAwait(false);
            int done = Interlocked.Increment(ref completed);
            if (done == files.Length || done % 10 == 0) progress?.Report($"{done} of {files.Length} textures checked");
        }).ConfigureAwait(false);
        return updated;

        static string PackageCache(string path, int mip)
        {
            var folder = Directory.GetParent(path)!.Parent!;
            return (mip < 0 ? folder : folder.Parent!).FullName;
        }

        async Task RefreshAsync(string path, TextureName name, TexturePlan plan, int mip)
        {
            string marker = path + ".imagery";
            string? signature = builder.ImagerySignature(name);
            if (areas is null && signature is null && !File.Exists(marker)) return;
            long written = File.GetLastWriteTimeUtc(path).Ticks;
            if (areas is null && signature is not null && File.Exists(marker) && File.ReadAllText(marker) == $"{written}:{signature}") return;

            var texture = new StreamedTexture(VirtualPath.Of("textures", name.Stem + ".dds"), name, plan, TileStore.DefaultMaxZoom);
            int first = Math.Max(0, mip);
            if (first >= texture.Layout.Levels) return;
            int size = texture.Layout.SizeOf(first), zoom = texture.ZoomFor(first);
            bool canRepair = builder.CanRepair(name, size);
            if (builder.RepairWithSelectedOnly && (!canRepair || rules.CloudDonorFor(name, size) is null)) return;
            string? review = builder.ReviewPath(name, zoom, size);
            if (builder.DeepRepair)
            {
                if (!canRepair) return;
                bool needsReview = TextureBuilder.ReviewPending(review, written, out bool knownPending);
                if (!knownPending && (!needsReview || !builder.HasCloudRecipe(name, zoom, size)
                    && !new CachedImageryTexture(path, name, plan, first).MayContainCloud(builder)))
                {
                    if (needsReview) TextureBuilder.RecordReview(review, written, pending: false, exhausted: false);
                    return;
                }
            }

            var stats = new TileStats();
            var ticket = new FetchTicket(FetchPriority.Warm);
            long weight = TextureStreamer.BuildWeight(size);
            await budget.WaitAsync(weight, ticket).ConfigureAwait(false);
            try
            {
                if (SystemCheck.IsXPlaneRunning()) throw new InvalidOperationException("Close X-Plane before refreshing cached imagery.");
                byte[] data = await builder.BuildChainAsync(name, texture.Layout, first, zoom, ticket, stats).ConfigureAwait(false);
                if (builder.RepairWithSelectedOnly && stats.NewCloudPatches == 0 && !stats.RemovedSnowPatch)
                {
                    builder.RecordImagery(path, name);
                    return;
                }
                if (builder.DeepRepair && stats.CloudSearch && stats.CloudPatches == 0 && !stats.RemovedSnowPatch)
                {
                    TextureBuilder.RecordReview(review, written, stats.CloudPending, stats.CloudExhausted);
                    return;
                }
                if (mip < 0) AtomicFile.Write(path, texture.Layout.Header, data);
                else AtomicFile.Write(path, data);
                Interlocked.Increment(ref updated);

                builder.RecordImagery(path, name);
                if (canRepair)
                    TextureBuilder.RecordReview(review, File.GetLastWriteTimeUtc(path).Ticks, stats.CloudPending,
                        stats.CloudExhausted, stats.CloudPatches);
            }
            finally { budget.Release(weight); }
        }
    }

    private TextureBuilder GetReferenceBuilder()
    {
        lock (_replacementBuilders)
        {
            return _referenceBuilder ??= new TextureBuilder(
                new TileSource(_settings.Providers!, _settings.DownloadWorkers, _settings.DownloadTimeout, _settings.DownloadAttempts),
                _settings.EncoderWorkers, _buffers);
        }
    }

    private TextureBuilder GetReplacementBuilder(ImageryChoice choice)
    {
        lock (_replacementBuilders)
        {
            var key = (choice.Source, choice.WaybackRelease);
            if (_replacementBuilders.TryGetValue(key, out TextureBuilder? builder)) return builder;
            string? template = choice.Source switch
            {
                "bing" or "esri" when choice.WaybackRelease is null => null,
                "wayback" when choice.WaybackRelease is > 0 =>
                    FormattableString.Invariant($"https://wayback.maptiles.arcgis.com/arcgis/rest/services/World_Imagery/WMTS/1.0.0/default028mm/MapServer/tile/{choice.WaybackRelease}/{{z}}/{{y}}/{{x}}"),
                _ => throw new InvalidDataException("Unknown imagery replacement source."),
            };
            TileSource source = new(choice.Source, template, _settings.DownloadWorkers, _settings.DownloadTimeout, _settings.DownloadAttempts);
            return _replacementBuilders[key] = new TextureBuilder(source, _settings.EncoderWorkers, _buffers);
        }
    }

    /// <summary>Keeps the cache within --cache-limit, removing the areas flown longest ago.</summary>
    private void TrimCache()
    {
        if (_settings.CacheLimitBytes <= 0 || _usage is null) return;
        try
        {
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            var (removed, freed) = CacheAreas.Trim(_settings.Cache, _settings.CacheLimitBytes, _usage);
            if (removed.Count > 0)
                Log.Step($"Cache limit {CacheInventory.FormatBytes(_settings.CacheLimitBytes)}: removed {removed.Count} area(s) flown longest ago " +
                         $"({string.Join(", ", removed.Take(12))}{(removed.Count > 12 ? ", ..." : "")}), {CacheInventory.FormatBytes(freed)} freed " +
                         $"in {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds:F1} s");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"The cache could not be kept within its limit: {ex.Message}");
        }
    }

    /// <summary>The flight report: the session's samples, saved for the window when X-Plane sent positions.</summary>
    private void ReportFlight()
    {
        ReportSample[] samples;
        lock (_timeline) samples = [.. _timeline];
        if (!samples.Any(s => s.Lat is not null)) return;
        Report = new FlightReport(_startedUtc, DateTime.UtcNow, _settings.Textures.FolderName, samples);
        // A flight long enough to say what X-Plane holds: the presets' graphics memory, as flown on this PC.
        if (_graphics is not null && Report.MinutesInFlight >= Tuner.MinMinutesInFlight)
        {
            GraphicsMemory memory = _graphics.Result();
            memory.Save(AppPaths.History);
            Log.Info("Photo textures in graphics memory at the peak: " +
                     string.Join(", ", GraphicsMemory.Sizes.Select(s => $"{s} px {CacheInventory.FormatBytes(memory.BytesAt(s))}")) +
                     (memory.AirportBySize is { } airports && airports.TryGetValue(memory.FlownSize, out long airportBytes)
                         ? $" (airports {CacheInventory.FormatBytes(airportBytes)} of it at {memory.FlownSize} px)" : ""));
        }
        Report.Save(FlightReport.PathFor(AppPaths.History));
        Log.Step($"Flight report: {Report.Duration.TotalMinutes:F0} min, {Report.DistanceKm:F0} km, {CacheInventory.FormatBytes(Report.Bytes)} downloaded " +
                 $"(peak {Report.PeakMbits:F0} Mbit/s), {Report.Builds} textures built, {Report.StandIns} reads without their real picture (stand-ins or flat)");
    }

    /// <summary>Takes the entries the start added out of scenery_packs.ini: their folders are no longer there for X-Plane.</summary>
    private void RemoveAddedSceneryPacks()
    {
        if (_addedToSceneryPacks.Count == 0 || _settings.CustomScenery is not { } customScenery) return;
        string names = string.Join(", ", _addedToSceneryPacks), file = Path.Join(customScenery, SceneryPacks.FileName);
        try
        {
            if (SceneryPacks.RemoveEntries(customScenery, _addedToSceneryPacks))
                Log.Info($"Removed {names} from {file} (added at the start)");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Could not remove {names} from {file}: {ex.Message}");
        }
    }

    /// <summary>Stops without the summaries, if <see cref="StopAsync(bool)"/> was not called.</summary>
    public void Dispose() => StopAsync(hurry: true, summaries: false).GetAwaiter().GetResult();

    /// <summary>The package name in front of a log line, when several packages are mounted.</summary>
    private string Label(PackageMount mount) => _mounts.Count > 1 ? $"{mount.Plan.Name}: " : "";

    /// <summary>The flight tuning: what this session measured, turned into suggestions, logged and saved for the window.</summary>
    private void ReviewFlight()
    {
        try
        {
            StreamingFacts? streaming = StreamingFacts.Combine([.. _mounts.Select(m => m.Streamer?.Facts()).OfType<StreamingFacts>()]);
            ReportSample[] samples;
            lock (_timeline) samples = [.. _timeline];
            double? peakMbits = samples.Length > 1 ? new FlightReport(_startedUtc, DateTime.UtcNow, "", samples).PeakMbits : null;
            ConnectionResult? test = ConnectionResult.Load(ConnectionResult.PathFor(SettingsDocument.DefaultPath));
            Review = Tuner.Review(_recorder.Facts(streaming, _tiles), CurrentSettings.From(_settings), DateTime.Now, test, peakMbits);
            Log.Step(Review.Describe());
            Review.Save(FlightReview.PathFor(AppPaths.History));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Warning($"Flight tuning skipped: {ex.Message}");
        }
    }

    /// <summary>Until the mount stops, notes every few seconds what the flight tuning needs over time.</summary>
    private async Task SampleAsync(CancellationToken stop)
    {
        while (true)
        {
            await Task.Delay(FlightRecorder.Interval, stop).ConfigureAwait(false);
            CpuSample cpu = _cpu.Sample();
            _readLog?.Cpu(cpu.Windows, cpu.Process);
            bool inFlight = _listener?.Latest is { } aircraft && DateTime.UtcNow - aircraft.ReceivedUtc < TimeSpan.FromSeconds(10);
            GateLimit limit = _mounts.Select(m => m.Streamer?.BuildLimit ?? GateLimit.None).FirstOrDefault(l => l != GateLimit.None);
            _recorder.Add(inFlight, _tiles?.QueuedDownloads > 0, limit, SystemMemory.Now(), Environment.WorkingSet);
            AircraftReport? at = inFlight ? _listener!.Latest : null;
            var sample = new ReportSample(Math.Round((DateTime.UtcNow - _startedUtc).TotalSeconds, 1), at?.Lat, at?.Lon, at?.GroundSpeedKt,
                _tiles?.TilesDownloaded ?? 0, _tiles?.BytesDownloaded ?? 0,
                _mounts.Sum(m => m.Streamer?.BuildsDone ?? 0), _mounts.Sum(m => m.Streamer?.StandInReads ?? 0), _mounts.Sum(m => m.Streamer?.Reads ?? 0));
            lock (_timeline)
                if (_timeline.Count < 100_000) _timeline.Add(sample);
            if (_timeline.Count % 60 == 0) // every 5 minutes
            {
                _usage?.Save();
            }
            if (_timeline.Count % 12 == 0 && _mounts.Any(m => m.Streamer is not null)) // every minute
            {
                _graphics ??= new GraphicsMemoryMeter(_settings.Textures.SizeFor(16), _settings.Textures.SizeFor(18));
                _graphics.Sample(_mounts.SelectMany(m => m.Streamer?.HeldDetail(GraphicsMemory.HeldFor) ?? []));
            }
        }
    }

    /// <summary>
    /// Until the mount stops, logs each package's prefetch summary every two minutes when it has changed, and the CPU
    /// and memory used in those two minutes.
    /// </summary>
    private async Task LogSummariesAsync(CancellationToken stop)
    {
        var logged = new long[_mounts.Count];
        while (true)
        {
            await Task.Delay(TimeSpan.FromMinutes(2), stop).ConfigureAwait(false);
            for (int i = 0; i < _mounts.Count; i++)
            {
                SceneryOverlay overlay = _mounts[i].Overlay;
                if (overlay.SummaryVersion == logged[i] || overlay.PrefetchSummary() is not { } summary) continue;
                logged[i] = overlay.SummaryVersion;
                Log.Info(Label(_mounts[i]) + summary);
            }
            Log.Info(LoadSummary());
        }
    }

    /// <summary>The CPU and memory line, with the build pictures in it (in use, and kept for the next builds).</summary>
    private string LoadSummary() =>
        _cpu.Summary() + (_buffers is { } b ? $"; build pictures {b.RentedBytes >> 20} MB in use, {b.KeptBytes >> 20} MB kept" : "") +
        (_tiles is { } t ? $"; downloaded tiles in RAM {t.CachedBytes >> 20} MB" : "") +
        (_memory is { FreedBytes: > 0 } m ? $", {m.FreedBytes >> 20} MB let go while Windows was short of memory" : "") +
        (_memory is { Compactions: > 0 } c ? $", heap compacted {c.Compactions} times" : "");
}
