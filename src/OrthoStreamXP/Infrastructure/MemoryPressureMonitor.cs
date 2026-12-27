using System.Runtime;
using OrthoStreamXP.Textures;
using OrthoStreamXP.Tuning;

namespace OrthoStreamXP;

/// <summary>How short the system is of physical memory, by its memory load and the bytes still available.</summary>
internal enum MemoryPressure
{
    /// <summary>Plenty: the build pictures are kept for the next builds as usual.</summary>
    Normal,
    /// <summary>Getting full (80 % load): only noted in the log.</summary>
    Moderate,
    /// <summary>
    /// Short (88 % load or under 1.5 GB available): idle build pictures and the texture levels X-Plane has no handle on
    /// are let go, the large-object heap is compacted when it has gaps, and builds ahead of X-Plane run two at a time.
    /// </summary>
    High,
    /// <summary>Very short (94 % or under 768 MB): as High with one build ahead at a time.</summary>
    Critical,
}

/// <summary>
/// Watches system memory every <see cref="Interval"/> while a mount runs and, when it runs short (X-Plane's scenery
/// loading, mostly), gives back what OrthoStreamXP holds only to save work: the build pictures idle between builds
/// (<see cref="BuildBufferPool.Trim"/>), the texture levels kept for X-Plane's next reads that no handle holds now (the
/// releases added with <see cref="AddRelease"/>), and the gaps they leave in the large-object heap, which only a
/// compacting collection returns to the system; through <see cref="Changed"/> the mount holds the builds ahead of X-Plane
/// to fewer at once (<see cref="AheadBuildsAt"/>). Nothing X-Plane is reading or waiting for is touched, and no texture
/// is made smaller or coarser: what was let go is read from disk or made again when asked for. One check is a single
/// system call.
/// </summary>
internal sealed class MemoryPressureMonitor : IDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    /// <summary>A kept build picture is let go once it has waited this long: while builds run back to back they reuse them.</summary>
    public static readonly TimeSpan KeepWhileBuilding = TimeSpan.FromSeconds(10);

    /// <summary>The texture levels no handle holds are let go at most this often (they are read or made again).</summary>
    public static readonly TimeSpan ReleaseEvery = TimeSpan.FromSeconds(10);

    /// <summary>The large-object heap is compacted at most this often: a blocking collection, a short pause of the file system.</summary>
    public static readonly TimeSpan CompactEvery = TimeSpan.FromSeconds(60);

    /// <summary>The large-object heap is compacted only when its gaps are this large.</summary>
    public const long CompactAboveBytes = 256L << 20;

    /// <summary>Load points (and 256 MB) a level must clear below its threshold before it is left: no flapping at the edge.</summary>
    private const int Hysteresis = 3;

    private const long Mb = 1L << 20;

    private readonly BuildBufferPool _buffers;
    private readonly Func<(int LoadPercent, long Available)?> _read;
    private readonly TimeProvider _time;
    private readonly ITimer? _timer;
    private readonly Lock _lock = new();
    private readonly List<Func<long>> _releases = [];
    private long? _lastRelease, _lastCompact;
    private long _freedBytes;
    private int _compactions;

    /// <param name="read">system memory load and available bytes (tests replace it).</param>
    /// <param name="start">Checks every <see cref="Interval"/>; false: only when <see cref="Check"/> is called (tests).</param>
    public MemoryPressureMonitor(BuildBufferPool buffers, Func<(int LoadPercent, long Available)?>? read = null, TimeProvider? time = null, bool start = true)
    {
        _buffers = buffers;
        _read = read ?? SystemMemory.Load;
        _time = time ?? TimeProvider.System;
        if (start) _timer = _time.CreateTimer(_ => Check(), null, Interval, Interval);
    }

    /// <summary>The level changed (raised on the checking thread, after the level's own actions).</summary>
    public event Action<MemoryPressure>? Changed;

    /// <summary>The level at the last check.</summary>
    public MemoryPressure Level { get; private set; }

    /// <summary>Bytes of build pictures and texture levels let go because memory was short, this session.</summary>
    public long FreedBytes => Interlocked.Read(ref _freedBytes);

    /// <summary>Compactions of the large-object heap because memory was short, this session.</summary>
    public int Compactions => Volatile.Read(ref _compactions);

    /// <summary>The gaps in the heap after the last collection (tests replace it).</summary>
    internal Func<long> Fragmented { get; init; } = () => GC.GetGCMemoryInfo().FragmentedBytes;

    /// <summary>A blocking collection that compacts the large-object heap too (tests replace it).</summary>
    internal Action Compact { get; init; } = () =>
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
    };

    /// <summary>Something more to let go when memory is short, returning the bytes let go (a streamer's unused levels).</summary>
    public void AddRelease(Func<long> release)
    {
        lock (_lock) _releases.Add(release);
    }

    /// <summary>The level of a memory load (percent of physical memory in use) with <paramref name="available"/> bytes left.</summary>
    public static MemoryPressure Classify(int loadPercent, long available) =>
        loadPercent >= 94 || available < 768 * Mb ? MemoryPressure.Critical
        : loadPercent >= 88 || available < 1536 * Mb ? MemoryPressure.High
        : loadPercent >= 80 ? MemoryPressure.Moderate
        : MemoryPressure.Normal;

    /// <summary>
    /// The level after <paramref name="previous"/>: up at once, down only once the load is clear of the lower threshold
    /// by <see cref="Hysteresis"/> points.
    /// </summary>
    public static MemoryPressure Next(MemoryPressure previous, int loadPercent, long available)
    {
        MemoryPressure now = Classify(loadPercent, available);
        if (now >= previous) return now;
        MemoryPressure cleared = Classify(loadPercent + Hysteresis, available - 256 * Mb);
        return cleared < previous ? (MemoryPressure)Math.Max((int)now, (int)cleared) : previous;
    }

    /// <summary>Reads system memory once and acts on the level; the timer calls it, tests call it directly.</summary>
    public void Check()
    {
        if (_read() is not { } memory) return;
        MemoryPressure? changed = null;
        lock (_lock)
        {
            MemoryPressure previous = Level;
            Level = Next(previous, memory.LoadPercent, memory.Available);
            long freed = 0;
            bool compacted = false;
            if (Level >= MemoryPressure.High)
            {
                freed = _buffers.Trim(KeepWhileBuilding);
                if (Allowed(_lastRelease, ReleaseEvery))
                {
                    _lastRelease = _time.GetTimestamp();
                    foreach (Func<long> release in _releases) freed += release();
                }
                // What was let go, and the build pictures of other sizes before it, are large objects: a background
                // collection frees them but leaves the gaps, which the system gets back only once the heap is compacted.
                if (Allowed(_lastCompact, CompactEvery) && Fragmented() > CompactAboveBytes)
                {
                    _lastCompact = _time.GetTimestamp();
                    Compact();
                    Interlocked.Increment(ref _compactions);
                    compacted = true;
                }
            }
            if (freed > 0) Interlocked.Add(ref _freedBytes, freed);
            if (Level != previous) changed = Level;
            if (Level != previous || compacted)
                Log.Info($"System memory {Level.ToString().ToLowerInvariant()}: {memory.LoadPercent} % in use, {memory.Available / Mb} MB available" +
                         (freed > 0 ? $"; let go {freed / Mb} MB" : "") + (compacted ? "; heap compacted" : ""));
        }
        if (changed is { } level) Changed?.Invoke(level);
    }

    /// <summary>
    /// How many builds ahead of X-Plane (load-ahead) may run at once at a level: all the budgets allow while memory is
    /// plentiful, two when it is short, one when very short. X-Plane's own reads are never held back, nor any
    /// texture's size or detail: the scenery ahead only arrives later.
    /// </summary>
    public static int? AheadBuildsAt(MemoryPressure level) => level switch
    {
        MemoryPressure.Critical => 1,
        MemoryPressure.High => 2,
        _ => null,
    };

    private bool Allowed(long? last, TimeSpan every) => last is not { } at || _time.GetElapsedTime(at) >= every;

    public void Dispose() => _timer?.Dispose();
}
