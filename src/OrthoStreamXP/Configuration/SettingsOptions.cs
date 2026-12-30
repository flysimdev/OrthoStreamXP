using OrthoStreamXP.Scenery;
using OrthoStreamXP.Textures;

namespace OrthoStreamXP;

/// <summary>The settings OrthoStreamXP knows, as the names of orthostreamxp.ini's lines.</summary>
internal static class SettingsOptions
{
    public const string DefaultSettingsFile = "orthostreamxp.ini";

    public static readonly SettingsSchema Schema = new SettingsSchema()
        .Add("source", "Existing scenery package folder (one package; or use base-packages)")
        .Add("base-packages", @"Folder of scenery packages: every subfolder with Earth nav data is mounted in X-Plane's Custom Scenery under its own name. Needs xplane")
        .Add(SkippedPackages.Setting, "Packages of base-packages not to mount, by folder name, comma-separated (switched off under Scenery packages on the Home page)")
        .Add("xplane",@"X-Plane folder: packages are mounted as Custom Scenery\<package name> (instead of mountpoint)")
        .Add("automatic-imagery-repair", "Automatically repair defective imagery (on or off, default: on)")
        .Add("imagery-live-preview", "Show proposed replacements in the imagery editor (on or off, default: on)")
        .Add("consistent-imagery", "Ignored legacy test setting")
        .Add("consistent-zoom-balanced", "Ignored legacy test setting")
        .Add("consistent-zoom-sharp", "Ignored legacy test setting")
        .Add("consistent-zoom-ultra", "Ignored legacy test setting")
        .Add("consistent-zoom-extra", "Ignored legacy test setting")
        .Add("manual-correction-folder", "Folder for exported and applied manual imagery (default: Manual Correction inside the cache)")
        .Add("scenery-packs", @"on or off: with xplane, move the mounted packages to the end of Custom Scenery\scenery_packs.ini (lowest priority, below airports and overlays), keeping the old file as scenery_packs.ini.bak (default: on)")
        .Add("cache", @"Directory for generated/cache files, one for every setup: each level-change and texture size gets its own <cache>\<level and sizes> subfolder, and with base-packages each package its own <package name> folder in that")
        .Add("log-output", "Where the log goes: none, console, log-file or both (default: both)")
        .Add("log-detail", "on or off: also log every texture and terrain file X-Plane asks for and every texture built, for finding a problem; the log is many times longer (default: off)")
        .Add("log-file", @"Log path (default: one file per session in %LOCALAPPDATA%\OrthoStreamXP\logs, the last 10 kept; each at most 20 MB)")
        .Add("mountpoint", "Nonexistent path WinFsp creates for the mount of source (or use xplane)")
        .Add("lazy-texture-store", "Optional folder of ready-made DDS files (a textures folder's contents), served when no downloaded version is available")
        .Add("texture-provider", "Generate missing DDS textures from bing, esri, geoportal (Poland's national orthophoto, asked only for tiles in Poland) or synthetic (or any name with texture-url). Several, comma-separated, are tried in order for each tile: esri,bing")
        .Add("texture-url", "XYZ URL template for the provider that is not built in; supports {x}, {y}, {z}, {q}, {s}")
        .Add("download-workers", "Parallel source-image downloads, shared by all DDS builds (default: 8)")
        .Add("download-timeout", $"Seconds one tile download attempt may take before it is retried on another server (default: {TileSource.DefaultTimeoutSeconds})")
        .Add("download-attempts", $"Tries per tile before its texture fails, 1-10 (default: {TileSource.DefaultAttempts})")
        .Add("dds-build-workers", "Maximum number of DDS textures generated concurrently, per mounted package; downloads stay limited by download-workers (default: 2)")
        .Add("encoder-workers", "CPU worker threads for resizing and BC1 DDS encoding (default: 4)")
        .Add("filesystem-threads", $"Threads answering X-Plane's file requests, 2-512. A request waiting for a texture build keeps its thread, so this must comfortably exceed the textures X-Plane waits for at once (default: {MountSettings.DefaultFileSystemThreads})")
        .Add("texture-quality", "No longer used: the texture size follows level-change (accepted so older settings files still load)")
        .Add("background-textures", "Build missing DDS files in a bounded background queue when a local DDS fallback exists", arity: 0)
        .Add("ground-detail", "How strong X-Plane's detail decals are over the photo scenery, 30-100 percent (a lower value is raised to 30). The terrain definitions name a decal library (DECAL_LIB) that sprinkles procedural grass, shrubs and dirt over the ground up close; it adds texture to X-Plane's own blurry land-class textures, but over sharp aerial photos it looks like noise. 100 keeps them as the packages define, and anything lower fades them (read from the X-Plane folder, so it needs xplane). Applied to the photo tiles' terrain definitions as X-Plane reads them; the packages' files are not changed. Takes effect at the next start (default: 30)")
        .Add("night-lights", "on or off: light the towns on the photo scenery at night. X-Plane's own scenery glows where it is a town; photo tiles are dark but for X-Plane's roads and buildings. With this on, each photo tile gets a night texture of street lamps, their glow and lit windows along X-Plane's roads (read from the overlay packages), which X-Plane fades in at dusk. Each is painted the first time X-Plane loads it and kept in the cache. The packages' files are not changed. Takes effect at the next start (default: off)")
        .Add("skip-photos-at-night", "on or off: at night in X-Plane (the sun lower than skip-photos-sun-below) download no detailed photos: the ground under the night lights is drawn from the low-zoom base, blurry, and what is already in the cache is shown as it is. In twilight, and before X-Plane sends where the sun is, the photos stream as usual. Saves downloads and processor time on night flights; needs mip-streaming. Takes effect at the next start (default: off)")
        .Add("skip-photos-sun-below", "Degrees, 0-18: how far below the horizon the sun in X-Plane must be before skip-photos-at-night skips the photos. 6 is the end of civil twilight, when the sky turns dark; 12 the end of nautical twilight, when the horizon fades; 18 full night. Lower skips more of the twilight; higher keeps the photos while the sky still lights the ground, and brings them back sooner at dawn. Takes effect at the next start (default: 9)")
        .Add("dynamic-quality", "on or off: Dynamic quality, the photos' detail follows the height above the ground. X-Plane wants nearly the same full-detail textures at 10,000 ft as at 1,000 ft, though from up there the detail cannot be seen; with this on, above dynamic-sharp-above the photos are fetched no sharper than Sharp's (2048 px), and above dynamic-balanced-above no sharper than Balanced's (1024 px). What is already in the cache is shown as it is. In a descent the height four minutes ahead counts, so the photos are sharp again before the ground comes close. Saves about half of the downloads in a climb and cruise; needs mip-streaming and track-aircraft. The Dynamic preset sets it with the values of its base (Extra, Ultra or Sharp: level-change); a step no coarser than the base is left out. Takes effect at the next start (default: off)")
        .Add("dynamic-base", "extra, ultra or sharp: the preset the window's Dynamic card is near the ground, kept here while another preset is chosen. What the photos are near the ground is level-change's (default: extra)")
        .Add("dynamic-sharp-above", $"Feet above the ground, 1000-40000: from this height Dynamic quality fetches the photos no sharper than Sharp's; they are sharp again 500 ft below it (default: {Scenery.DynamicOptions.DefaultSharpAboveFt:0})")
        .Add("dynamic-balanced-above", $"Feet above the ground, 1000-60000, or off: from this height Dynamic quality fetches the photos no sharper than Balanced's; it must be higher than dynamic-sharp-above (default: {Scenery.DynamicOptions.DefaultBalancedAboveFt:0})")
        .Add("lazy-terrain-listing","Show an empty terrain directory listing; DSF-referenced .ter files remain directly accessible", arity: 0)
        .Add("prefetch-loaded-scenery", "on or off: build the textures of each DSF X-Plane loads as soon as it opens the DSF's terrain definitions, before X-Plane asks for them one by one (default: on)")
        .Add("track-aircraft", "Follow the aircraft through X-Plane's UDP DATA output (row 20) and build the loaded scenery's textures ahead of it", arity: 0)
        .Add("xplane-address", "Where X-Plane listens for UDP requests; the aircraft position is requested from it, so nothing has to be set up in X-Plane (default: 127.0.0.1:49000)")
        .Add("xplane-arguments", "What the window adds to X-Plane's command line when it starts X-Plane, such as --allow_reshade (the mount itself does not use it)")
        .Add("position-port", "Local UDP port the aircraft position arrives on (default: 49005)")
        .Add("prefetch-radius-km", "Width either side of the predicted path, and the radius around a slow or stationary aircraft (default: 5 km)")
        .Add("prefetch-lookahead-seconds", $"How far ahead to prefetch, as flying time at the current ground speed: 120 s is 7.4 km at 120 kt, 28 km at 450 kt (default: {MountSettings.DefaultLookaheadSeconds})")
        .Add("prefetch-textures", "Maximum DDS files to queue per position update, nearest along the path first (default: 8)")
        .Add("level-change", "The quality preset: -2 Balanced, -1 Sharp, 0 Ultra, 1 Extra (default: 0). Each downloads fixed zooms for the areas' textures (ZL16/17) and the airports' (ZL18 and finer): Balanced 15/16, Sharp 16/17, Ultra 17/18, Extra 17/19. Each level keeps its textures in its own cache subfolder. It also sets the texture size, the detail the tiles hold, never shrunk: ZL16 textures 2048 px at -2, 4096 at -1, 8192 at 0 and +1; ZL18 textures 1024 at -2, 2048 at -1, 4096 at 0, 8192 at +1 (at most 8192)")
        .Add("resolution-balanced", ResolutionHelp("Balanced"))
        .Add("resolution-sharp", ResolutionHelp("Sharp"))
        .Add("resolution-ultra", ResolutionHelp("Ultra"))
        .Add("resolution-extra", ResolutionHelp("Extra"))
        .Add("resolution-dynamic", ResolutionHelp("Dynamic"))
        .Add("provisional-lod", "Cold-run speedup: if the full DDS is not ready within provisional-wait seconds, serve a same-size image built from tiles N zoom levels coarser (N=2 downloads 16 tiles instead of 256). 0 disables. Needs background-textures or track-aircraft (default: 2)")
        .Add("provisional-wait", "Seconds to wait for the full-detail DDS before serving the provisional one (default: 2.0)")
        .Add("mip-streaming", "on or off: serve photo textures level by level, as X-Plane reads them. Each read is answered with the best imagery at hand, and only the levels X-Plane reads are downloaded, at the zoom they need, so a cold start downloads full detail only next to the aircraft. Off builds every texture whole before X-Plane gets it, with provisional-lod (default: on)")
        .Add("near-wait", $"Streaming: seconds a read of near or middle scenery may wait for real imagery while a flight starts or X-Plane loads another place (its loading screen and the time parked after it); X-Plane will not read those textures again while the aircraft is parked (default: {MountSettings.DefaultNearWait})")
        .Add("max-wait", $"Streaming: seconds such a read may wait in flight before X-Plane gets a stand-in stretched from coarser imagery; the real imagery is fetched behind it for X-Plane's next read (default: {MountSettings.DefaultMaxWait})")
        .Add("build-memory", $"Streaming: MB of memory the builds may hold together while their tiles arrive, each at its own size (about 4.6 x size² bytes: 1.2 MB at 512 px, 18 MB at 2048 px, 74 MB at 4096 px, 295 MB at 8192 px). It limits how many full-size textures build at once, while the small levels far scenery needs run many together, up to {TextureStreamer.DefaultMaxBuilds} (default: {MountSettings.DefaultBuildMemoryMb})")
        .Add("build-tiles", $"Streaming: tiles the builds may download together. Finer imagery costs more tiles per texture (a ZL16 texture: 1024 at zoom 17, 4096 at zoom 18), so this keeps full-size builds from filling the connection; builds done ahead of X-Plane get half of it, so its own reads always find room. At about 1000 tiles a second the default is half a minute of downloads (default: {TextureStreamer.DefaultBuildTiles})")
        .Add("paging-k", $"Streaming: the constant of the paging model (which mip level X-Plane wants at which distance), as the flight tuning measures it in flight (default: auto, a guess from X-Plane's window and field of view, else {PagingModel.DefaultK})")
        .Add("cache-limit", "The most the cache's textures may take, in GB: when over it, the areas flown longest ago are removed at the start and the stop, down to 90% of it. The low-zoom base and the logs do not count (default: 0, no limit)")
        .Add("match-colours", "No longer used: the colour matching between photos was removed (accepted so older settings files still load)")
        .Add("match-strength", "No longer used: the colour matching between photos was removed (accepted so older settings files still load)")
        .Add("seasons", "on or off: colour the photo textures for the season of X-Plane's date and the place: autumn leaves, bare trees and resting fields in winter, fresh green in spring; conifers, roofs, roads and water stay. The cache keeps the imagery as downloaded (default: off)")
        .Add("season-strength", $"How strong the seasonal colours are, 0-100 percent (default: {SeasonOptions.DefaultStrength})")
        .Add("season", @"auto (X-Plane's date and the place, by the calendar), satellite (the same, but grass and fields as green as NASA's satellite record of the last year shows the place against its greenest month: a coast green in winter, a dry summer, the tropics' dry season; trees keep the calendar; about 2 MB downloaded once a year for each area of 500 km, kept with the low-zoom base, the calendar where there is none), or a season for everywhere: early-spring, spring, summer, early-autumn, autumn, late-autumn, winter (default: auto)")
        .Add("exposure", $"How much light the photo textures let through, {Exposure.Min}-{Exposure.Full} percent: less darkens them evenly, as a camera's exposure, where they look brighter than X-Plane's own scenery. The cache keeps the imagery as downloaded (default: {Exposure.Full})")
        .Add("season-land-cover", "No longer used: the seasons go by the colours alone (accepted so older settings files still load)")
        .Add("read-log", @"on or off: log every open and read X-Plane makes through the mount, the camera position, the CPU in use every 5 s and every streamed build with what it downloaded, as CSV files in the logs folder (reads-*.csv, camera-*.csv, builds-*.csv), for finding a problem; the flight tuning measures the paging model without them (default: off)");

    private static string ResolutionHelp(string preset) =>
        $"full, medium or low: how much the {preset} preset's textures are shrunk from the detail its imagery holds. Full keeps it; medium halves the textures of " +
        "the wide ZL16 areas (8192 px: 4096) and keeps the airports' ZL18 ones; low halves them all. From the same downloads, for less graphics memory, RAM and disk " +
        "(only halving: X-Plane takes no texture whose size is not a power of two). Used while the settings are at that preset; " +
        "each resolution keeps its textures in its own cache subfolder (default: full)";
}
