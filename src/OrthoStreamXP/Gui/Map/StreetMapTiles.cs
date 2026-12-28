using System.Globalization;
using System.Net;
using System.Reflection;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using OrthoStreamXP.Setup;
using SkiaSharp;

namespace OrthoStreamXP.Gui;

/// <summary>One OpenStreetMap tile: zoom, column from 180°W, row from the top of the map.</summary>
internal readonly record struct StreetMapTile(int Zoom, int X, int Y);

internal interface IStreetMapTiles : IAsyncDisposable
{
    event EventHandler? TileLoaded;
    Bitmap? TryGet(StreetMapTile tile);
    void Want(IReadOnlyList<StreetMapTile> tiles);
}

/// <summary>Owns the Build map's visible OpenStreetMap demand, disk cache and UI bitmaps.</summary>
internal sealed class StreetMapTiles : IStreetMapTiles
{
    public const int MaxZoom = 19;
    private const int MemoryTiles = 768, Workers = 4;
    private const string Server = "https://tile.openstreetmap.org";
    private static readonly TimeSpan KeepOnDisk = TimeSpan.FromDays(14), RetryAfter = TimeSpan.FromMinutes(2);

    private readonly string _folder;
    private readonly HttpClient _http;
    private readonly TimeProvider _clock;
    private readonly CancellationTokenSource _stop = new();

    // Demand, operation tracking and native image ownership all belong to the UI dispatcher.
    private readonly Dictionary<StreetMapTile, LinkedListNode<(StreetMapTile Tile, Bitmap Image)>> _memory = [];
    private readonly LinkedList<(StreetMapTile Tile, Bitmap Image)> _recent = new();
    private readonly Dictionary<StreetMapTile, DateTimeOffset> _failed = [];
    private readonly HashSet<StreetMapTile> _loading = [];
    private readonly Queue<StreetMapTile> _wanted = new();
    private readonly List<Task> _workers = [];
    private Task? _disposal;
    private bool _closing;

    public StreetMapTiles() : this(
        new SocketsHttpHandler { MaxConnectionsPerServer = Workers, AutomaticDecompression = DecompressionMethods.All },
        Path.Join(AppPaths.Root, "osm"), TimeProvider.System)
    { }

    internal StreetMapTiles(HttpMessageHandler handler, string cacheRoot, TimeProvider clock)
    {
        _folder = cacheRoot;
        _clock = clock;
        string version = typeof(StreetMapTiles).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0";
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(20),
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"OrthoStreamXP/{version} (X-Plane scenery tool; tile picker map)");
    }

    public event EventHandler? TileLoaded;

    /// <summary>Returns a borrowed image for immediate drawing on the UI thread.</summary>
    public Bitmap? TryGet(StreetMapTile tile)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_closing || !_memory.TryGetValue(tile, out var node)) return null;
        _recent.Remove(node);
        _recent.AddFirst(node);
        return node.Value.Image;
    }

    public void Want(IReadOnlyList<StreetMapTile> tiles)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_closing) return;
        DateTimeOffset now = _clock.GetUtcNow();
        foreach (StreetMapTile expired in _failed.Where(pair => now - pair.Value >= RetryAfter).Select(pair => pair.Key).ToArray())
            _failed.Remove(expired);
        _wanted.Clear();
        var seen = new HashSet<StreetMapTile>();
        foreach (StreetMapTile tile in tiles)
            if (!_memory.ContainsKey(tile) && !_loading.Contains(tile) && !_failed.ContainsKey(tile) && seen.Add(tile))
                _wanted.Enqueue(tile);
        StartWorkers();
    }

    private void StartWorkers()
    {
        _workers.RemoveAll(worker => worker.IsCompleted);
        while (!_closing && _loading.Count < Workers && _wanted.TryDequeue(out StreetMapTile tile))
        {
            _loading.Add(tile);
            _workers.Add(WorkAsync(tile, _stop.Token));
        }
    }

    private async Task WorkAsync(StreetMapTile tile, CancellationToken token)
    {
        Pixels? pixels = null;
        try
        {
            pixels = await Task.Run(() => LoadAsync(tile, token), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            // An unavailable or invalid tile is eligible for a later request.
        }
        catch (Exception ex)
        {
            Log.Error("Could not load a street map tile", ex);
        }

        // Retire the in-flight key on the UI thread even when the request was canceled.
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            _loading.Remove(tile);
            if (_closing || token.IsCancellationRequested) return;
            try
            {
                if (pixels is null) _failed[tile] = _clock.GetUtcNow();
                else
                {
                    Remember(tile, UiBitmaps.FromBgra(pixels.Data, pixels.Width, pixels.Height, pixels.Width * 4));
                    TileLoaded?.Invoke(this, EventArgs.Empty);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Could not publish a street map tile", ex);
                _failed[tile] = _clock.GetUtcNow();
            }
            finally
            {
                StartWorkers();
            }
        }, DispatcherPriority.Background, CancellationToken.None);
    }

    private async Task<Pixels?> LoadAsync(StreetMapTile tile, CancellationToken token)
    {
        string relative = string.Create(CultureInfo.InvariantCulture, $"{tile.Zoom}/{tile.X}/{tile.Y}.png");
        string path = Path.Join(_folder, relative);
        var file = new FileInfo(path);
        bool exists = file.Exists;
        if (exists && _clock.GetUtcNow() - file.LastWriteTimeUtc < KeepOnDisk)
        {
            Pixels? saved = await ReadDiskAsync(path, token).ConfigureAwait(false);
            if (saved is not null) return saved;
        }

        byte[] bytes;
        try
        {
            bytes = await _http.GetByteArrayAsync(new Uri($"{Server}/{relative}"), token).ConfigureAwait(false);
        }
        catch (HttpRequestException) when (exists)
        {
            return await ReadDiskAsync(path, token).ConfigureAwait(false);
        }

        Pixels? image = Decode(bytes);
        if (image is null) return null;
        token.ThrowIfCancellationRequested();
        try
        {
            AtomicFile.Write(path, bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Info($"Could not cache a street map tile: {ex.Message}");
        }
        return image;
    }

    private static async Task<Pixels?> ReadDiskAsync(string path, CancellationToken token)
    {
        try
        {
            return Decode(await File.ReadAllBytesAsync(path, token).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static unsafe Pixels? Decode(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        using SKCodec? codec = SKCodec.Create(stream);
        if (codec is null || codec.EncodedFormat != SKEncodedImageFormat.Png) return null;
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        // A null destination colour space keeps PNG channel values regardless of embedded ICC metadata.
        if (info.Width is <= 0 or > 4096 || info.Height is <= 0 or > 4096) return null;
        var data = new byte[checked(info.Width * info.Height * 4)];
        fixed (byte* address = data)
            if (codec.GetPixels(info, (IntPtr)address) != SKCodecResult.Success) return null;
        return new Pixels(data, info.Width, info.Height);
    }

    private void Remember(StreetMapTile tile, Bitmap image)
    {
        if (_memory.ContainsKey(tile))
        {
            image.Dispose();
            return;
        }
        _memory[tile] = _recent.AddFirst((tile, image));
        if (_memory.Count <= MemoryTiles) return;
        var last = _recent.Last!;
        _memory.Remove(last.Value.Tile);
        _recent.RemoveLast();
        last.Value.Image.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposal is not null) return new ValueTask(_disposal);
        _closing = true;
        _wanted.Clear();
        _disposal = DrainAsync();
        return new ValueTask(_disposal);
    }

    internal Task WhenCurrentLoadsCompleteAsync() => Task.WhenAll(_workers);

    private async Task DrainAsync()
    {
        try
        {
            await _stop.CancelAsync().ConfigureAwait(true);
            await WhenCurrentLoadsCompleteAsync().ConfigureAwait(true);
        }
        finally
        {
            _http.Dispose();
            _stop.Dispose();
            foreach (var entry in _recent) entry.Image.Dispose();
            _recent.Clear();
            _memory.Clear();
            _workers.Clear();
            _failed.Clear();
        }
    }

    private sealed record Pixels(byte[] Data, int Width, int Height);
}
