using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime;
using System.Security.Cryptography;
using OrthoStreamXP.Textures;
using SkiaSharp;

// Offline benchmarks of the texture pipeline: every stage on the same deterministic imagery, timed (median of several
// runs after a warm-up) with the bytes it allocated, and a SHA-256 of its output so a faster version can be shown to
// make the very same bytes. Usage: OrthoStreamXP.Benchmarks [--quick] [--out results.csv]

bool quick = args.Contains("--quick");
string? csv = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault();
int workers = 4; // the default encoder-workers
int runs = quick ? 3 : 9;

Console.WriteLine($"OrthoStreamXP benchmarks  {DateTime.Now:yyyy-MM-dd HH:mm}  .NET {Environment.Version}  " +
                  $"CPUs {Environment.ProcessorCount}  ServerGC {GCSettings.IsServerGC}  BC1 {Dds.Encoder}  encoder-workers {workers}");
Console.WriteLine();

var results = new List<string> { "stage,median_ms,min_ms,alloc_kb_per_op,sha256" };

// Source imagery: 16 x 16 synthetic tiles (one 4096 px texture's worth) as JPEGs, as the providers send them.
const int Span = Tiles.TextureSpan, Zoom = 16, Col0 = 33_216, Row0 = 22_528;
var jpegs = new Dictionary<(int X, int Y), byte[]>();
for (int y = 0; y < Span; y++)
for (int x = 0; x < Span; x++)
    jpegs[(x, y)] = EncodeJpeg(Images.SyntheticTile(Col0 + x, Row0 + y, Zoom));
byte[] oneJpeg = jpegs[(3, 5)];
Console.WriteLine($"Source: {jpegs.Count} JPEG tiles, mean {jpegs.Values.Average(j => j.Length) / 1024:F1} KB");
Console.WriteLine();
if (args.Contains("--ram"))
{
    // What stays in RAM once textures are built and read (see RamScenario).
    RamScenario.Run(oneJpeg);
    return;
}

byte[] tileRgb = new byte[Tiles.TileBytes];
Bench("Tile decode (JPEG 256 px)", 200, () => Images.DecodeTileInto(oneJpeg, tileRgb), () => tileRgb);
Bench("Tile check (download validation)", 200, () => Images.CheckTile(oneJpeg), () => []);
Bench("Transparency check (JPEG)", 200, () => Images.HasTransparentPixels(oneJpeg), () => []);

byte[] picture2048 = Stitch(2048);
byte[] picture4096 = Stitch(4096);
byte[]? upscaled = null;
Bench("Bicubic 2048 -> 4096", 1, () => upscaled = Images.ResizeBicubic(picture2048, 2048, 2048, 4096, 4096, workers), () => upscaled!);
byte[]? halved = null;
Bench("Box half 4096 -> 2048", 1, () => halved = Images.BoxHalf(picture4096, 4096, 4096, workers), () => halved!);
byte[] half = new byte[2048 * 2048 * 3];
Bench("Linear-light mip 4096 -> 2048", 1, () => MipFilter.HalfInto(picture4096, 4096, 4096, half, workers), () => half);
byte[] sharpened = new byte[picture4096.Length];
Bench("Sharpen 4096 (100 %)", 1, () => { picture4096.CopyTo(sharpened, 0); Sharpening.Apply(sharpened, 4096, 4096, workers, 1.0); }, () => sharpened);
byte[]? level = null;
Bench("BC1 level 4096 (+ refinement)", 1, () => level = Dds.EncodeLevel(picture4096, 4096, workers), () => level!);
var pool = new BuildBufferPool(BuildBufferPool.DefaultCapacityBytes);
byte[]? chain = null;
Bench("Mip chain + BC1, 4096", 1, () => chain = Dds.EncodeChain(picture4096, DdsLayout.For(4096), 0, workers, pool), () => chain!);

// The whole build as a mount makes it: tiles "downloaded" (from memory), checked, decoded, stitched, sharpened, mips, BC1.
var server = new MemoryTileServer(jpegs, Col0, Row0);
using (var source = new TileSource([new ImageryProvider("bench", "http://bench/{z}/{x}/{y}")], 8, handler: server))
{
    var builder = new TextureBuilder(source, workers, pool);
    if (!TextureName.TryParseStem($"{Row0}_{Col0}_BI{Zoom}", out TextureName name)) throw new InvalidOperationException("bad texture name");
    byte[]? built = null;
    Bench("Build 4096 texture end to end", 1,
        () => built = builder.BuildChainAsync(name, DdsLayout.For(4096), 0, Zoom, new FetchTicket(FetchPriority.Warm), new TileStats()).GetAwaiter().GetResult(),
        () => built!);
    Bench("Build 2048 texture end to end", 1,
        () => built = builder.BuildChainAsync(name, DdsLayout.For(2048), 0, Zoom, new FetchTicket(FetchPriority.Warm), new TileStats()).GetAwaiter().GetResult(),
        () => built!);
}

// Many builds in a row: the heap the process is left with, and how often it collected.
{
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    int gen0 = GC.CollectionCount(0), gen1 = GC.CollectionCount(1), gen2 = GC.CollectionCount(2);
    long allocated = GC.GetTotalAllocatedBytes(true);
    var server2 = new MemoryTileServer(jpegs, Col0, Row0);
    using var source = new TileSource([new ImageryProvider("bench", "http://bench/{z}/{x}/{y}")], 8, handler: server2);
    var builder = new TextureBuilder(source, workers, pool);
    if (!TextureName.TryParseStem($"{Row0}_{Col0}_BI{Zoom}", out TextureName name)) throw new InvalidOperationException("bad texture name");
    int builds = quick ? 6 : 20;
    long peakWorkingSet = 0, peakPrivate = 0;
    var watch = Stopwatch.StartNew();
    // Two at a time, as dds-build-workers = 2 does.
    for (int i = 0; i < builds; i += 2)
    {
        Task.WaitAll(
            builder.BuildChainAsync(name, DdsLayout.For(4096), 0, Zoom, new FetchTicket(FetchPriority.Warm), new TileStats()),
            builder.BuildChainAsync(name, DdsLayout.For(4096), 0, Zoom, new FetchTicket(FetchPriority.Warm), new TileStats()));
        using var self = Process.GetCurrentProcess();
        peakWorkingSet = Math.Max(peakWorkingSet, self.WorkingSet64);
        peakPrivate = Math.Max(peakPrivate, self.PrivateMemorySize64);
    }
    watch.Stop();
    double allocatedMb = (GC.GetTotalAllocatedBytes(true) - allocated) / 1048576.0;
    var info = GC.GetGCMemoryInfo(GCKind.Any);
    string line = string.Create(CultureInfo.InvariantCulture,
        $"{builds} builds of 4096 (2 at once): {watch.Elapsed.TotalSeconds:F2} s, {builds / watch.Elapsed.TotalSeconds:F2} textures/s, " +
        $"allocated {allocatedMb:F0} MB ({allocatedMb / builds:F1} MB/build), GCs gen0/1/2 {GC.CollectionCount(0) - gen0}/{GC.CollectionCount(1) - gen1}/{GC.CollectionCount(2) - gen2}, " +
        $"peak working set {peakWorkingSet / 1048576} MB, peak private {peakPrivate / 1048576} MB, heap after {info.HeapSizeBytes / 1048576} MB, " +
        $"GC pause {GC.GetTotalPauseDuration().TotalMilliseconds:F0} ms total");
    Console.WriteLine();
    Console.WriteLine(line);
    results.Add($"sustained,{watch.Elapsed.TotalMilliseconds / builds:F2},,{allocatedMb * 1024 / builds:F0},");
}

if (csv is not null) File.WriteAllLines(csv, results);
return;

void Bench(string stage, int innerLoops, Action body, Func<byte[]> output)
{
    body(); // warm-up (JIT, pools)
    string hash = Convert.ToHexString(SHA256.HashData(output()))[..16];
    var times = new List<double>();
    long allocatedTotal = 0;
    for (int r = 0; r < runs; r++)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        long totalBefore = GC.GetTotalAllocatedBytes(true);
        long started = Stopwatch.GetTimestamp();
        for (int i = 0; i < innerLoops; i++) body();
        times.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds / innerLoops);
        allocatedTotal += GC.GetTotalAllocatedBytes(true) - totalBefore;
        _ = before;
    }
    times.Sort();
    double median = times[times.Count / 2], kbPerOp = allocatedTotal / 1024.0 / runs / innerLoops;
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"{stage,-36} median {median,9:F3} ms   min {times[0],9:F3} ms   alloc {kbPerOp,10:F1} KB/op   out {hash}"));
    results.Add(string.Create(CultureInfo.InvariantCulture, $"{stage},{median:F4},{times[0]:F4},{kbPerOp:F1},{hash}"));
}

byte[] Stitch(int size)
{
    // The texture's 16 x 16 tiles at full detail, shrunk to size by exact halving, as the build does.
    byte[] full = new byte[Span * Tiles.TilePx * Span * Tiles.TilePx * 3];
    int width = Span * Tiles.TilePx;
    for (int ty = 0; ty < Span; ty++)
    for (int tx = 0; tx < Span; tx++)
    {
        byte[] rgb = Images.DecodeTile(jpegs[(tx, ty)]);
        for (int y = 0; y < Tiles.TilePx; y++)
            Buffer.BlockCopy(rgb, y * Tiles.TilePx * 3, full, ((ty * Tiles.TilePx + y) * width + tx * Tiles.TilePx) * 3, Tiles.TilePx * 3);
    }
    byte[] image = full;
    for (int w = width; w > size; w >>= 1) image = Images.BoxHalf(image, w, w, 1);
    return image;
}

static byte[] EncodeJpeg(byte[] rgb)
{
    var info = new SKImageInfo(Tiles.TilePx, Tiles.TilePx, SKColorType.Rgba8888, SKAlphaType.Opaque);
    using var bitmap = new SKBitmap(info);
    Span<byte> rgba = System.Runtime.InteropServices.MemoryMarshal.CreateSpan(
        ref System.Runtime.InteropServices.MemoryMarshal.GetReference(bitmap.GetPixelSpan()), bitmap.ByteCount);
    for (int i = 0, o = 0; i < rgb.Length; i += 3, o += 4)
    {
        rgba[o] = rgb[i];
        rgba[o + 1] = rgb[i + 1];
        rgba[o + 2] = rgb[i + 2];
        rgba[o + 3] = 255;
    }
    using SKData data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 85);
    return data.ToArray();
}

/// <summary>Answers tile requests from memory, as a provider would, without the network.</summary>
internal sealed class MemoryTileServer(Dictionary<(int X, int Y), byte[]> tiles, int col0, int row0) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string[] parts = request.RequestUri!.AbsolutePath.Trim('/').Split('/');
        int x = int.Parse(parts[1], CultureInfo.InvariantCulture) - col0, y = int.Parse(parts[2], CultureInfo.InvariantCulture) - row0;
        var response = tiles.TryGetValue((x, y), out byte[]? jpeg)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(jpeg) }
            : new HttpResponseMessage(HttpStatusCode.NotFound);
        return Task.FromResult(response);
    }
}
