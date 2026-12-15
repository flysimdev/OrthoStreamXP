using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Textures;

internal sealed record BuildResult(
    int Bytes, int Size, int Hits, int Misses, int Calls, int Fallbacks,
    double DownloadS, double FetchStitchS, double ResizeS, double MipmapS, double BC1EncodeS,
    double EncodeS, double WriteS, double TotalS);

/// <summary>Builds DDS textures from source tiles: fetch, stitch, resize, sharpen, mipmaps, BC1, atomic write.</summary>
/// <param name="buffers">The pictures streamed builds work in (default: <see cref="BuildBufferPool.DefaultCapacityBytes"/>).</param>
internal sealed class TextureBuilder(TileSource tiles, int encoderWorkers, BuildBufferPool? buffers = null)
{
    public int EncoderWorkers { get; } = Math.Clamp(encoderWorkers, 1, 16);

    public TileSource Source => tiles;

    public BuildBufferPool Buffers { get; } = buffers ?? new BuildBufferPool(BuildBufferPool.DefaultCapacityBytes);
    public ImageryReplacements? Replacements { get; init; }
    public ManualImagery? ManualImagery { get; init; }
    public Func<ImageryChoice, TextureBuilder>? ReplacementBuilder { get; init; }
    public Func<TextureBuilder>? ReferenceBuilder { get; init; }
    public bool AutomaticImageryRepair { get; init; } = true;
    public bool DeepRepair { get; init; }
    public bool PersistCloudRecipes { get; init; } = true;
    public bool ProcessesClouds => AutomaticImageryRepair && ReplacementBuilder is not null && !Source.IsSynthetic;
    private readonly ConcurrentDictionary<(TextureName Reference, string Provider, int? Release, string? ReferenceProvider, int? ReferenceRelease),
        Lazy<Task<ImageryMatch>>> _tones = new();
    private readonly Lazy<Task<int[]>> _cloudArchives = new(LoadCloudArchivesAsync);
    private readonly ConcurrentDictionary<string, Lazy<HashSet<string>>> _repairIndex = new();
    private static readonly HttpClient WaybackHttp = new() { Timeout = TimeSpan.FromSeconds(8) };
    private sealed record RepairPatch(ImageryChoice Choice, string ImageHash, byte[] Mask, int Zoom,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        bool DownloadParents = false);
    private sealed record RepairAttempt(string Source, int? Release, int Zoom);
    private sealed record RepairRecipe(int Version, string OriginalHash, List<RepairPatch> Patches,
        List<RepairAttempt>? Attempts = null, bool Pending = false, DateTime CheckedUtc = default);
    private const int RepairVersion = 22;
    public bool RepairWithSelectedOnly { get; init; }

    public bool CanRepair(TextureName name, int size) =>
        ManualImagery?.Find(name, size) is null && ReplacementBuilder is not null && !Source.IsSynthetic &&
        Replacements?.CloudRepairDeleted(name) != true &&
        (Replacements?.CloudDonorFor(name, size) is not null || ProcessesClouds);

    public string? ReviewPath(TextureName name, int zoom, int size) =>
        Replacements is null ? null : Path.ChangeExtension(Replacements.RepairRecipePath(name, zoom, size), "review");

    public bool HasCloudRecipe(TextureName name, int zoom, int size)
    {
        if (Replacements is null) return false;
        string path = Replacements.RepairRecipePath(name, zoom, size);
        string folder = Path.GetDirectoryName(path)!;
        var index = _repairIndex.GetOrAdd(folder, static directory => new Lazy<HashSet<string>>(() =>
        {
            try
            {
                return Directory.Exists(directory)
                    ? Directory.EnumerateFiles(directory, "*.json").Select(file => Path.GetFileName(file).Split('.')[0])
                        .ToHashSet(StringComparer.Ordinal)
                    : [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
        }));
        return index.Value.Contains(Path.GetFileNameWithoutExtension(path));
    }

    public static bool ReviewPending(string? reviewPath, long stamp, out bool knownPending)
    {
        knownPending = false;
        if (reviewPath is null || !File.Exists(reviewPath)) return true;
        try
        {
            string[] fields = File.ReadAllText(reviewPath).Split(' ');
            if (fields.Length is not (3 or 4 or 5) || fields[0] != stamp.ToString(System.Globalization.CultureInfo.InvariantCulture)
                || !long.TryParse(fields[2], out long next)) return true;
            knownPending = fields[1] == "pending";
            if (fields.Length == 3 || fields[3] != RepairVersion.ToString(System.Globalization.CultureInfo.InvariantCulture)) return true;
            return knownPending && DateTime.UtcNow.Ticks >= next;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    public static int? ReviewedPatches(string? reviewPath, long stamp)
    {
        if (reviewPath is null || !File.Exists(reviewPath)) return null;
        try
        {
            string[] fields = File.ReadAllText(reviewPath).Split(' ');
            return fields.Length == 5 && fields[0] == stamp.ToString(System.Globalization.CultureInfo.InvariantCulture)
                && int.TryParse(fields[4], out int patches) && patches >= 0 ? patches : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static void RecordReview(string? reviewPath, long stamp, bool pending, bool exhausted, int? patches = null)
    {
        if (reviewPath is null) return;
        try
        {
            long next = exhausted ? DateTime.UtcNow.AddDays(7).Ticks : DateTime.UtcNow.Ticks;
            int applied = patches ?? ReviewedPatches(reviewPath, stamp) ?? -1;
            AtomicFile.Write(reviewPath, System.Text.Encoding.UTF8.GetBytes(
                FormattableString.Invariant($"{stamp} {(pending ? "pending" : "clean")} {next} {RepairVersion} {applied}")));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Detail($"Could not record cloud review: {ex.Message}");
        }
    }

    /// <summary>
    /// Builds <paramref name="textureName"/> from tiles at (file zoom + <paramref name="levelChange"/>).
    /// <paramref name="lodDrop"/> &gt; 0 lowers the fetch zoom further for a fast provisional image.
    /// </summary>
    public async Task<BuildResult> BuildAsync(string textureName, int size, string destination, int lodDrop = 0, int levelChange = 0)
    {
        if (size is < 4 or > TextureSizing.MaxSize || (size & (size - 1)) != 0) throw new InvalidDataException("Invalid texture size");
        if (!TextureName.TryParseFile(textureName, out TextureName name))
            throw new InvalidDataException($"Unsupported DDS texture name: {textureName}");

        int drop = Math.Clamp(lodDrop, 0, 3);
        int zoomShift = Math.Max(-4, Math.Clamp(levelChange, -4, TexturePlan.MaxLevel) - drop);
        int fetchZoom = name.Zoom + zoomShift;
        if (fetchZoom is < 1 or > 23) throw new InvalidDataException("Level change moves the fetch zoom outside 1..23");

        var total = Stopwatch.StartNew();
        var stats = new TileStats();
        using IDisposable buildScope = tiles.BeginBuild();
        var fetchStitch = Stopwatch.StartNew();
        var (stitched, stitchedSize, _) = await FetchPictureAsync(name, fetchZoom, size,
            new FetchTicket(drop > 0 ? FetchPriority.Read : FetchPriority.Warm), stats, pool: false).ConfigureAwait(false);
        fetchStitch.Stop();

        double encodeStarted = total.Elapsed.TotalSeconds;
        var resize = Stopwatch.StartNew();
        byte[] baseImage = PictureAt(stitched, stitchedSize, size, name);
        resize.Stop();
        byte[] dds = Dds.Encode(baseImage, size, size, EncoderWorkers, out double mipmapS, out double bc1S);
        double writeS = AtomicFile.Write(destination, dds);
        if (drop == 0) RecordImagery(destination, name);
        return new BuildResult(dds.Length, size, stats.Hits, stats.Misses, stats.Calls, stats.Fallbacks,
            stats.DownloadSeconds, fetchStitch.Elapsed.TotalSeconds, resize.Elapsed.TotalSeconds, mipmapS, bc1S,
            total.Elapsed.TotalSeconds - encodeStarted, writeS, total.Elapsed.TotalSeconds);
    }

    public void RecordImagery(string destination, TextureName name)
    {
        string marker = destination + ".imagery";
        if (ImagerySignature(name) is { } signature)
            AtomicFile.Write(marker, System.Text.Encoding.UTF8.GetBytes($"{File.GetLastWriteTimeUtc(destination).Ticks}:{signature}"));
        else if (File.Exists(marker))
            File.Delete(marker);
    }

    public string? ImagerySignature(TextureName name)
    {
        string? rule = Replacements?.SignatureFor(name, Source.Provider);
        if (Replacements?.CloudRepairDeleted(name) == true) rule += "\ncloud-repair-deleted";
        if (Replacements?.CloudDonorFor(name, 1) is { } donor)
            rule = FormattableString.Invariant($"{rule}\ncloud-donor:{donor.WaybackRelease}:{donor.MaximumSize}");
        if (ManualImagery?.Find(name, 1) is not { } manual) return rule;
        return FormattableString.Invariant($"{rule}\nmanual:{manual}:{File.GetLastWriteTimeUtc(manual).Ticks}");
    }

    public bool MatchesCachedImagery(string destination, TextureName name)
    {
        if (Replacements is null && ManualImagery is null) return true;
        string? signature = ImagerySignature(name);
        string marker = destination + ".imagery";
        try
        {
            if (!File.Exists(marker)) return signature is null;
            return signature is not null && File.ReadAllText(marker) == $"{File.GetLastWriteTimeUtc(destination).Ticks}:{signature}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// The BC1 data of mip levels <paramref name="firstMip"/> to the last of a texture laid out as
    /// <paramref name="layout"/>, made from tiles at <paramref name="zoom"/> (the zoom that level needs).
    /// </summary>
    public async Task<byte[]> BuildChainAsync(TextureName name, DdsLayout layout, int firstMip, int zoom, FetchTicket ticket, TileStats stats)
    {
        int size = layout.SizeOf(firstMip);
        using IDisposable buildScope = tiles.BeginBuild();
        // The stitched picture lives only for this build: pooled, so builds reuse it instead of each leaving up to
        // 192 MB of large object behind.
        var (image, imageSize, pooled) = await FetchPictureAsync(name, zoom, size, ticket, stats, pool: true).ConfigureAwait(false);
        try
        {
            return Dds.EncodeChain(PictureAt(image, imageSize, size, name), layout, firstMip, EncoderWorkers, Buffers);
        }
        finally
        {
            if (pooled) Buffers.Return(image);
        }
    }

    private async Task<(byte[] Rgb, int Size, bool Pooled)> FetchPictureAsync(
        TextureName name, int zoom, int size, FetchTicket ticket, TileStats stats, bool pool)
    {
        var picture = await FetchBasePictureAsync(name, zoom, size, size, ticket, stats, pool).ConfigureAwait(false);
        if (ManualImagery?.Find(name, size) is not null || Replacements is null || ReplacementBuilder is null) return picture;
        try
        {
            var bands = Replacements.OutsideFor(name, size);
            if (bands.Length == 0) return picture;
            if (CanRepair(name, size)) zoom = Math.Max(zoom, name.Zoom - 6);
            await foreach (var transition in PrepareOutsideAsync(name, zoom, picture.Size, size, bands, ticket, stats))
                transition.Render(picture.Rgb, picture.Size, copyDonor: false);
            return picture;
        }
        catch
        {
            if (picture.Pooled) Buffers.Return(picture.Rgb);
            throw;
        }
    }

    private async Task<(byte[] Rgb, int Size, bool Pooled)> FetchBasePictureAsync(
        TextureName name, int zoom, int size, int ruleSize, FetchTicket ticket, TileStats stats, bool pool)
    {
        if (ManualImagery?.Find(name, ruleSize) is { } manual)
        {
            var image = Images.Decode(File.ReadAllBytes(manual));
            if (image.Width != image.Height || image.Width < size)
                throw new InvalidDataException($"Invalid manual imagery for {name.Stem}.");
            return (ResizeTo(image.Rgb, image.Width, size), size, false);
        }
        ImageryChoice? choice = Replacements?.ChoiceFor(name, ruleSize);
        if (CanRepair(name, ruleSize))
        {
            // Even the smallest output mip needs enough source detail to recognize clouds.
            zoom = Math.Max(zoom, name.Zoom - 6);
            size = Math.Max(size, 64);
        }
        if (Replacements is null || choice is null || choice.Source == "auto" || ReplacementBuilder is null)
        {
            var picture = await FetchRegionAsync(name, zoom, size, ticket, stats, pool: pool).ConfigureAwait(false);
            try
            {
                await RepairCloudsAsync(picture.Rgb, picture.Size, name, zoom, ticket, stats, Source.Provider.Split(',')[0], null, ruleSize).ConfigureAwait(false);
                return picture;
            }
            catch
            {
                if (picture.Pooled) Buffers.Return(picture.Rgb);
                throw;
            }
        }

        var prepared = await PrepareReplacementAsync(name, zoom, size, ruleSize, choice, ticket, stats, preview: false).ConfigureAwait(false);
        return (prepared.Render(choice, copy: false), prepared.Size, false);
    }

    public async Task<PreparedImageryPreview?> PreparePreviewAsync(TextureName name, int zoom, int size, int ruleSize,
        IReadOnlySet<TextureName> editing, bool entireArea, FetchTicket ticket, TileStats stats)
    {
        if (CanRepair(name, ruleSize)) zoom = Math.Max(zoom, name.Zoom - 6);
        var rules = Replacements!;
        if (entireArea || editing.Contains(name))
        {
            if (rules.ChoiceFor(name, ruleSize) is not { Source: not "auto" } choice) return null;
            return new(await PrepareReplacementAsync(name, zoom, size, ruleSize, choice, ticket, stats, preview: true).ConfigureAwait(false),
                [], EditingPicture: true);
        }
        if (ManualImagery?.Find(name, ruleSize) is not null) return null;
        var bands = rules.OutsideFor(name, ruleSize, preview: true)
            .Where(band => editing.Contains(band.Origin) || band.Choice.TransitionFraction > 0).ToArray();
        var picture = await FetchBasePictureAsync(name, zoom, size, ruleSize, ticket, stats, pool: false).ConfigureAwait(false);
        var transitions = new List<PreparedOutsideTransition>();
        await foreach (var transition in PrepareOutsideAsync(name, zoom, picture.Size, ruleSize, bands, ticket, stats, editing))
            transitions.Add(transition);
        return new(new(picture.Rgb, picture.Size, null, null, ImageryMatch.Neutral, []),
            [.. transitions], EditingPicture: false);
    }

    private async IAsyncEnumerable<PreparedOutsideTransition> PrepareOutsideAsync(TextureName name, int zoom, int size, int ruleSize,
        OutsideTransition[] bands, FetchTicket ticket, TileStats stats, IReadOnlySet<TextureName>? editing = null)
    {
        foreach (var group in bands.GroupBy(band => (
            Choice: band.Choice with { MaximumSize = null, Revision = null },
            Reference: Replacements!.ReferenceFor(band.Origin, band.Choice, band.Choice.MaximumSize ?? 1),
            Editing: editing?.Contains(band.Origin) == true)))
        {
            var (choice, reference, isEditing) = group.Key;
            var donor = await PrepareReplacementAsync(name, zoom, size, ruleSize, choice, ticket, stats,
                preview: false, reference).ConfigureAwait(false);
            yield return new(donor with { Source = ResizeTo(donor.Source, donor.Size, size), Size = size },
                group.ToArray(), choice, isEditing);
        }
    }

    public async Task<PreparedImageryReplacement> PrepareReplacementAsync(TextureName name, int zoom, int size, int ruleSize,
        ImageryChoice choice, FetchTicket ticket, TileStats stats, bool preview, TextureName? toneReference = null)
    {
        ImageryReplacements rules = Replacements!;
        TextureBuilder alternate = ReplacementBuilder!(choice);
        using IDisposable scope = alternate.Source.BeginBuild();
        TextureName? reference = choice.Exclusive ? rules.SurroundingReferenceFor(name, choice)
            : toneReference ?? rules.ReferenceFor(name, choice, choice.BlendOutside ? choice.MaximumSize ?? 1 : ruleSize);
        var match = ImageryMatch.Neutral;
        if (!choice.DisableAutomaticColourCorrection && reference is { } sample)
        {
            var neighbor = rules.ChoiceFor(sample);
            if (ImageryReplacements.SameImagery(neighbor, choice)) neighbor = null;
            var correctionKey = (sample, choice.Source, choice.WaybackRelease, neighbor?.Source, neighbor?.WaybackRelease);
            var correction = _tones.GetOrAdd(correctionKey, _ =>
                new Lazy<Task<ImageryMatch>>(() => MeasureMatchAsync(alternate, sample, ticket, stats, neighbor)));
            try
            {
                match = await correction.Value.ConfigureAwait(false);
            }
            catch
            {
                _tones.TryRemove(new(correctionKey, correction));
                throw;
            }
        }
        var (replacement, replacementSize) = await alternate.FetchRegionAsync(name, zoom, size, ticket, stats,
            downloadParents: choice.Source == "wayback").ConfigureAwait(false);
        await RepairCloudsAsync(replacement, replacementSize, name, zoom, ticket, stats, choice.Source, choice.WaybackRelease, ruleSize).ConfigureAwait(false);
        if (choice.Exclusive || choice.BlendOutside)
            return new(replacement, replacementSize, null, null, match, []);
        var edges = rules.ExposedEdges(name, choice, ruleSize);
        byte[]? ordinary = null, protection = null;
        if ((preview || choice.TransitionFraction > 0) && edges.Length > 0)
        {
            var (original, ordinarySize) = await FetchReferenceAsync(name, zoom, size, ticket, stats).ConfigureAwait(false);
            protection = ImageryReplacement.ProtectClearReplacement(
                ResizeTo(original, ordinarySize, CloudRepair.SampleSize),
                ResizeTo(replacement, replacementSize, CloudRepair.SampleSize));
            ordinary = ResizeTo(original, ordinarySize, replacementSize);
        }
        return new(replacement, replacementSize, ordinary, protection, match, edges);
    }

    private async Task RepairCloudsAsync(byte[] image, int size, TextureName name, int zoom, FetchTicket ticket, TileStats stats,
        string source, int? release, int? ruleSize = null)
    {
        long start = Stopwatch.GetTimestamp();
        try
        {
            await RepairCloudsCoreAsync(image, size, name, zoom, ticket, stats, source, release, ruleSize ?? size).ConfigureAwait(false);
        }
        finally
        {
            if (stats.CloudSearch) stats.CloudSeconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
        }
    }

    private async Task RepairCloudsCoreAsync(byte[] image, int size, TextureName name, int zoom, FetchTicket ticket, TileStats stats,
        string source, int? release, int ruleSize)
    {
        if (!CanRepair(name, ruleSize) || ReplacementBuilder is null || size < 64) return;
        ImageryChoice? donor = Replacements?.CloudDonorFor(name, ruleSize);
        if (donor is not null && donor.Source == source && donor.WaybackRelease == release) donor = null;
        if (RepairWithSelectedOnly && donor is null) return;
        const int sampleSize = CloudRepair.SampleSize;
        byte[] sample = ResizeTo(image, size, sampleSize);
        bool cloud = CloudRepair.MayContainCloud(sample) || CloudRepair.MayContainHaze(sample);
        if (!cloud && !RepairWithSelectedOnly) return;
        stats.CloudSearch = true;
        byte[] originalSample = (byte[])sample.Clone();
        string originalHash = Hash(sample);
        string? legacyPath = Replacements?.RepairRecipePath(name, zoom, size);
        string? automaticPath = legacyPath is null ? null
            : Path.ChangeExtension(legacyPath, $"{source}-{release ?? 0}-{originalHash}.json");
        string? path = automaticPath is not null && donor is not null
            ? Path.ChangeExtension(automaticPath, "selected.json") : automaticPath;
        var repaired = new bool[sampleSize * sampleSize];
        var cloudAnchors = new byte[repaired.Length / 8];
        var patches = new List<RepairPatch>();
        var attempted = new HashSet<RepairAttempt>();
        bool moreCandidates = false, retryCandidate = false;
        bool denseCloud = CloudRepair.MayContainCloud(sample, 96);
        bool selectedFirst = RepairWithSelectedOnly && donor is not null;
        if (selectedFirst)
        {
            // Detect against the original. Earlier feathered patches may leave thin cloud that falls below the detector's thresholds.
            await TrySelectedDonorAsync(donor!).ConfigureAwait(false);
        }
        if ((ReadRecipe(path) ?? ReadRecipe(automaticPath) ?? ReadRecipe(legacyPath)) is { } saved && saved.Version is >= 15 and <= RepairVersion && saved.OriginalHash == originalHash && saved.Patches.All(patch => patch.Mask.Any(value => value != byte.MaxValue)))
        {
            if (saved.Attempts is not null) attempted.UnionWith(saved.Attempts);
            bool restored = true;
            foreach (RepairPatch patch in saved.Patches)
            {
                if (await TryRepairAsync(patch.Choice, patch).ConfigureAwait(false)) continue;
                restored = false;
                break;
            }
            if (!restored && RepairWithSelectedOnly) return;
            if (!restored) attempted.Clear();
            if (restored && donor is null && !NeedsRepair())
            {
                if (path is not null && (!File.Exists(path) || stats.NewCloudPatches > 0 || stats.RemovedSnowPatch)) SaveRecipe(path);
                return;
            }
        }

        if (donor is not null)
        {
            if (!selectedFirst) await TrySelectedDonorAsync(donor).ConfigureAwait(false);
            stats.CloudPending = NeedsRepair();
            stats.CloudExhausted = !retryCandidate;
            if (path is not null) SaveRecipe(path);
            return;
        }

        if (!NeedsRepair()) return;
        IReadOnlyList<RepairRecipe> nearby = ReadNearbyRecipes();
        var providers = new List<ImageryChoice>();
        if (source is "bing" or "esri") providers.Add(new(source == "esri" ? "bing" : "esri", null, 0));
        else providers.AddRange([new("bing", null, 0), new("esri", null, 0)]);
        foreach (ImageryChoice candidate in providers)
            if (!patches.Any(patch => patch.Choice == candidate) && NeedsRepair())
                await TryRepairAsync(candidate).ConfigureAwait(false);
        if (NeedsRepair()) await TryWaybackAsync(zoom, 3).ConfigureAwait(false);
        if (NeedsRepair() && zoom < (DeepRepair ? 20 : name.Zoom))
        {
            int finerZoom = zoom + 1;
            foreach (ImageryChoice candidate in providers)
                if (NeedsRepair()) await TryRepairAsync(candidate, candidateZoom: finerZoom).ConfigureAwait(false);
            if (NeedsRepair()) await TryWaybackAsync(finerZoom, 2).ConfigureAwait(false);
        }
        stats.CloudPending = NeedsRepair();
        stats.CloudExhausted = stats.CloudPending && !moreCandidates && !retryCandidate;
        if (stats.CloudPending) Log.Detail($"Unrepaired cloud cover for {name.Stem} at zoom {zoom}");

        async Task TrySelectedDonorAsync(ImageryChoice selected)
        {
            await TryRepairAsync(selected, candidateZoom: zoom).ConfigureAwait(false);
            if (NeedsRepair() && zoom < 20)
                await TryRepairAsync(selected, candidateZoom: zoom + 1).ConfigureAwait(false);
        }

        async Task TryWaybackAsync(int candidateZoom, int quickLimit)
        {
            int[] releases = await LocalWaybackReleasesAsync(name, candidateZoom, CloudRepair.CloudiestPoint(sample)).ConfigureAwait(false);
            var hints = nearby.SelectMany(recipe => recipe.Patches)
                .Where(patch => patch.Zoom == candidateZoom && patch.Mask.Any(value => value != byte.MaxValue))
                .Select(patch => patch.Choice.WaybackRelease).OfType<int>().Where(releases.Contains);
            int[] remaining = hints.Concat(releases).Distinct().Where(id => id != release)
                .Where(id => !attempted.Contains(new("wayback", id, candidateZoom))
                    && !patches.Any(patch => patch.Choice.WaybackRelease == id && patch.Zoom == candidateZoom)).ToArray();
            IEnumerable<int> candidates = remaining;
            if (!DeepRepair)
            {
                // Neighbouring Wayback editions often share the same photograph. Reserve one attempt
                // for a different part of the local history while keeping the in-flight download budget.
                int? oldest = releases.Reverse().Where(remaining.Contains).Select(id => (int?)id).FirstOrDefault();
                candidates = remaining.Take(quickLimit - 1).Concat(oldest is int id ? [id] : []).Distinct();
                moreCandidates |= remaining.Length > quickLimit;
            }
            foreach (int id in candidates)
            {
                if (!NeedsRepair()) break;
                await TryRepairAsync(new("wayback", id, 0), candidateZoom: candidateZoom).ConfigureAwait(false);
            }
        }

        IReadOnlyList<RepairRecipe> ReadNearbyRecipes()
        {
            if (Replacements is null) return [];
            var found = new List<RepairRecipe>();
            try
            {
                foreach (string file in Replacements.NearbyRepairRecipes(name).Take(64))
                    if (ReadRecipe(file) is { Version: >= 12 } recipe) found.Add(recipe);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Detail($"Could not read nearby repair recipes for {name.Stem}: {ex.Message}");
            }
            return found;
        }

        if (path is not null) SaveRecipe(path);

        void SaveRecipe(string destination)
        {
            if (!PersistCloudRecipes) return;
            try
            {
                AtomicFile.Write(destination, JsonSerializer.SerializeToUtf8Bytes(
                    new RepairRecipe(RepairVersion, originalHash, patches, [.. attempted], stats.CloudPending, DateTime.UtcNow)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warning($"Could not save imagery repair for {name.Stem}: {ex.Message}");
            }
        }

        async Task<bool> TryRepairAsync(ImageryChoice candidate, RepairPatch? previous = null, int? candidateZoom = null)
        {
            int fetchZoom = previous?.Zoom ?? candidateZoom ?? zoom;
            var attempt = new RepairAttempt(candidate.Source, candidate.WaybackRelease, fetchZoom);
            if (previous is null && attempted.Contains(attempt)) return false;
            try
            {
                TextureBuilder builder = ReplacementBuilder(candidate);
                using IDisposable scope = builder.Source.BeginBuild();
                bool downloadParents = candidate.Source == "wayback" && (previous?.DownloadParents ?? selectedFirst);
                var (alternate, alternateSize) = await builder.FetchRegionAsync(name, fetchZoom, size, ticket, stats,
                    downloadParents: downloadParents).ConfigureAwait(false);
                if (alternateSize < size) { retryCandidate = true; return false; }
                byte[] comparison = ResizeTo(alternate, alternateSize, sampleSize);
                string hash = Hash(comparison);
                byte[]? candidateMask = previous is null ? DetectCandidate(comparison)
                    : previous.ImageHash == hash && previous.Mask.Length == repaired.Length / 8 ? previous.Mask : null;
                if (previous is not null && candidateMask is null) return false;
                if (previous is null) attempted.Add(attempt);
                byte[]? mask = CloudRepair.ExtendShadows(originalSample, sample, comparison, repaired, candidateMask, cloudAnchors,
                    extend: !RepairWithSelectedOnly || previous is null || candidate.WaybackRelease == donor?.WaybackRelease,
                    reach: selectedFirst && previous is null ? (byte)12 : (byte)20);
                if (mask is null) return false;
                byte[]? filtered = SnowInImagery.RemoveSnow(comparison, originalSample, mask);
                if (!ReferenceEquals(filtered, mask))
                {
                    if (previous is not null) stats.RemovedSnowPatch = true;
                    Log.Detail($"Snow-covered imagery skipped for {name.Stem}: {candidate.Source} {candidate.WaybackRelease} at zoom {fetchZoom}");
                }
                if (filtered is null) return previous is not null;
                mask = (byte[])filtered.Clone();
                for (int i = 0; i < repaired.Length; i++)
                    if (repaired[i]) mask[i / 8] &= (byte)~(1 << (i % 8));
                if (!mask.AsSpan().ContainsAnyExcept((byte)0)) return previous is not null;
                CloudRepair.Apply(image, ResizeTo(alternate, alternateSize, size), size, sample, comparison, repaired, mask);
                sample = ResizeTo(image, size, sampleSize);
                patches.Add(new(candidate, hash, mask, fetchZoom, downloadParents));
                stats.CloudPatches++;
                if (previous is null || !mask.AsSpan().SequenceEqual(previous.Mask)) stats.NewCloudPatches++;
                Log.Info($"Imagery repair for {name.Stem}: {candidate.Source} {candidate.WaybackRelease} at zoom {fetchZoom} (cloud or shadow)");
                return true;
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException or TaskCanceledException or InvalidDataException)
            {
                retryCandidate = true;
                return false;
            }
        }

        byte[]? DetectCandidate(byte[] comparison) =>
            (selectedFirst ? CloudRepair.DetectSelectedClouds(sample, comparison, repaired) : null)
            ?? (denseCloud ? CloudRepair.DetectCloudRegion(sample, comparison, repaired) : null)
            ?? CloudRepair.Detect(sample, comparison, repaired)
            ?? CloudRepair.DetectHaze(sample, comparison, repaired);
        bool NeedsRepair() => repaired.Contains(false) &&
            (!cloud || CloudRepair.MayContainCloud(sample) || CloudRepair.MayContainHaze(sample));

        static string Hash(byte[] pixels) => Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(pixels.AsSpan(0, sampleSize * sampleSize * 3)));

        static RepairRecipe? ReadRecipe(string? path)
        {
            if (path is null || !File.Exists(path)) return null;
            try { return JsonSerializer.Deserialize<RepairRecipe>(File.ReadAllBytes(path)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
        }
    }

    private async Task<int[]> LocalWaybackReleasesAsync(TextureName texture, int zoom, (double X, double Y) point)
    {
        int[] catalog = await _cloudArchives.Value.ConfigureAwait(false);
        if (catalog.Length == 0) return [];
        double scale = Math.ScaleB(1, zoom - texture.Zoom);
        int row = (int)((texture.Row + Tiles.TextureSpan * point.Y) * scale);
        int col = (int)((texture.Col + Tiles.TextureSpan * point.X) * scale);
        var releases = new List<int>();
        var sizes = new HashSet<int>();
        int index = 0;
        try
        {
            for (int attempt = 0; index < catalog.Length && attempt < (DeepRepair ? catalog.Length : 12); attempt++)
            {
                string url = FormattableString.Invariant($"https://wayback.maptiles.arcgis.com/arcgis/rest/services/World_Imagery/MapServer/tilemap/{catalog[index]}/{zoom}/{row}/{col}");
                using var stream = await WaybackHttp.GetStreamAsync(url).ConfigureAwait(false);
                using var json = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);
                JsonElement item = json.RootElement;
                if (!FirstInt(item, "data", out int available) || available == 0) break;
                int release = FirstInt(item, "select", out int local) && local > 0 ? local : catalog[index];
                if ((!FirstInt(item, "size", out int bytes) || sizes.Add(bytes)) && !releases.Contains(release))
                    releases.Add(release);
                int changedAt = Array.IndexOf(catalog, release, index);
                index = Math.Max(index, changedAt) + 1;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or JsonException)
        {
            Log.Warning($"Wayback local history unavailable for {texture.Stem}: {ex.Message}");
        }
        if (releases.Count > 0)
        {
            Log.Info($"Wayback local releases for {texture.Stem}: {string.Join(", ", releases)}");
            return releases.ToArray();
        }
        return DeepRepair ? catalog : catalog.Where((_, position) => position % Math.Max(1, catalog.Length / 6) == 0).Take(6).ToArray();

        static bool FirstInt(JsonElement item, string property, out int value)
        {
            value = 0;
            return item.TryGetProperty(property, out JsonElement array) && array.ValueKind == JsonValueKind.Array
                && array.GetArrayLength() > 0 && array[0].ValueKind == JsonValueKind.Number && array[0].TryGetInt32(out value);
        }
    }

    private static async Task<int[]> LoadCloudArchivesAsync()
    {
        try
        {
            using var stream = await WaybackHttp.GetStreamAsync("https://s3-us-west-2.amazonaws.com/config.maptiles.arcgis.com/waybackconfig.json").ConfigureAwait(false);
            using var catalog = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);
            var releases = new List<(int Id, string Title)>();
            foreach (JsonProperty property in catalog.RootElement.EnumerateObject())
                if (int.TryParse(property.Name, out int id) && property.Value.TryGetProperty("itemTitle", out var title)
                    && title.GetString() is { } label)
                    releases.Add((id, label));
            return releases.OrderByDescending(item => item.Title, StringComparer.Ordinal).Select(item => item.Id).ToArray();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or JsonException)
        {
            Log.Warning($"Imagery repair could not load Esri Wayback releases: {ex.Message}");
            return [];
        }
    }

    private async Task<ImageryMatch> MeasureMatchAsync(TextureBuilder alternate, TextureName reference,
        FetchTicket ticket, TileStats stats, ImageryChoice? surroundingChoice)
    {
        const int sampleSize = 128;
        int zoom = Math.Max(1, reference.Zoom - 2);
        try
        {
            var (ordinary, ordinarySize) = await FetchReferenceAsync(reference, zoom, sampleSize, ticket, stats, surroundingChoice).ConfigureAwait(false);
            var (replacement, replacementSize) = await alternate.FetchRegionAsync(reference, zoom, sampleSize, ticket, stats,
                downloadParents: alternate.Source.Provider == "wayback").ConfigureAwait(false);
            return ImageryReplacement.MeasureMatch(ResizeTo(replacement, replacementSize, sampleSize), ResizeTo(ordinary, ordinarySize, sampleSize));
        }
        catch (TileNotAvailableException ex)
        {
            Log.Detail($"Could not match the surroundings at {reference.Stem}: {ex.Message}");
            return ImageryMatch.Neutral;
        }
    }

    private async Task<(byte[] Rgb, int Size)> FetchReferenceAsync(TextureName name, int zoom, int size, FetchTicket ticket, TileStats stats,
        ImageryChoice? choice = null)
    {
        TextureBuilder reference = choice is { Source: not "auto" } ? ReplacementBuilder!(choice) : ReferenceBuilder?.Invoke() ?? this;
        using IDisposable scope = reference.Source.BeginBuild();
        return await reference.FetchRegionAsync(name, zoom, size, ticket, stats,
            downloadParents: choice?.Source == "wayback").ConfigureAwait(false);
    }

    /// <summary>
    /// The texture's area in tiles of <paramref name="zoom"/>, as one square RGB image. Its size is the detail those
    /// tiles have, except that detail beyond <paramref name="size"/> is shrunk away tile by tile as they arrive (exact
    /// box filter, no seams) instead of stitching a huge image. At a zoom so coarse that one tile holds the whole
    /// texture, the image is the texture's part of that tile.
    /// </summary>
    public async Task<(byte[] Rgb, int Size)> FetchRegionAsync(TextureName name, int zoom, int size, FetchTicket ticket, TileStats stats,
        bool downloadParents = false)
    {
        var (rgb, regionSize, _) = await FetchRegionAsync(name, zoom, size, ticket, stats, pool: false, downloadParents).ConfigureAwait(false);
        return (rgb, regionSize);
    }

    /// <param name="pool">
    /// Stitch into an array from <see cref="Buffers"/>; when the result says Pooled, the caller returns it there once done.
    /// </param>
    private async Task<(byte[] Rgb, int Size, bool Pooled)> FetchRegionAsync(TextureName name, int zoom, int size, FetchTicket ticket,
        TileStats stats, bool pool, bool downloadParents = false)
    {
        if (zoom is < 1 or > 23) throw new InvalidDataException("The fetch zoom is outside 1..23");
        int shift = zoom - name.Zoom;
        if (shift < -4)
        {
            // One tile covers 2^(-shift-4) textures across: crop this texture's square out of it.
            int coarser = -shift;
            int x = name.Col >> coarser, y = name.Row >> coarser;
            byte[] tile = downloadParents
                ? (await RegionTileAsync(x, y, zoom, ticket, stats, downloadParents).ConfigureAwait(false)).ToRgb()
                : await tiles.GetTileAsync(x, y, zoom, ticket, stats).ConfigureAwait(false);
            int part = Math.Max(1, Tiles.TilePx * Tiles.TextureSpan >> coarser);
            int left = ((name.Col & ((1 << coarser) - 1)) * Tiles.TilePx) >> coarser, top = ((name.Row & ((1 << coarser) - 1)) * Tiles.TilePx) >> coarser;
            return (Crop(tile, Tiles.TilePx, left, top, part), part, false);
        }

        int span = Shift(Tiles.TextureSpan, shift);
        int originX = Shift(name.Col, shift), originY = Shift(name.Row, shift);
        int fullSize = Tiles.TilePx * span, tilePx = Tiles.TilePx, stitchedSize = fullSize;
        if (fullSize > size && fullSize % size == 0)
        {
            int factor = fullSize / size;
            if ((factor & (factor - 1)) == 0 && factor <= Tiles.TilePx)
            {
                tilePx = Tiles.TilePx / factor;
                stitchedSize = size;
            }
        }
        int length = stitchedSize * stitchedSize * 3;
        // Every pixel is written by a tile, so a pooled array needs no clearing.
        byte[] stitched = pool ? Buffers.Rent(length) : new byte[length];
        try
        {
            var jobs = new Task[span * span];
            for (int i = 0; i < jobs.Length; i++)
                jobs[i] = CopyTileAsync(i % span, i / span, originX, originY, zoom, ticket, stitched, stitchedSize, tilePx, stats, downloadParents);
            await Task.WhenAll(jobs).ConfigureAwait(false); // all of them finished, failed or not: nothing writes into it after
        }
        catch
        {
            if (pool) Buffers.Return(stitched);
            throw;
        }
        return (stitched, stitchedSize, pool);
    }

    /// <summary>
    /// The texture's area at <paramref name="zoom"/> from tiles already at hand (RAM or the low-zoom base), or null
    /// when one is missing. It never downloads, so it can answer X-Plane at once. At most 4 x 4 tiles.
    /// </summary>
    public (byte[] Rgb, int Size)? TryStoredRegion(TextureName name, int zoom)
    {
        int shift = zoom - name.Zoom;
        if (shift < -4)
        {
            int coarser = -shift;
            if (tiles.TryGetStored(name.Col >> coarser, name.Row >> coarser, zoom) is not { } tile) return null;
            int part = Math.Max(1, Tiles.TilePx * Tiles.TextureSpan >> coarser);
            int left = ((name.Col & ((1 << coarser) - 1)) * Tiles.TilePx) >> coarser, top = ((name.Row & ((1 << coarser) - 1)) * Tiles.TilePx) >> coarser;
            return (Crop(tile, Tiles.TilePx, left, top, part), part);
        }
        int span = Shift(Tiles.TextureSpan, shift);
        if (span > 4) return null;
        int originX = Shift(name.Col, shift), originY = Shift(name.Row, shift), size = span * Tiles.TilePx;
        byte[] image = new byte[size * size * 3];
        for (int row = 0; row < span; row++)
        for (int column = 0; column < span; column++)
        {
            if (tiles.TryGetStored(originX + column, originY + row, zoom) is not { } tile) return null;
            for (int y = 0; y < Tiles.TilePx; y++)
                Buffer.BlockCopy(tile, y * Tiles.TilePx * 3, image, ((row * Tiles.TilePx + y) * size + column * Tiles.TilePx) * 3, Tiles.TilePx * 3);
        }
        return (image, size);
    }

    /// <summary>Whether the low-zoom base holds every tile of the texture's area at <paramref name="zoom"/> (a cheap check, nothing is read).</summary>
    public bool StoreHasRegion(TextureName name, int zoom)
    {
        if (tiles.Store is not { } store || !store.Covers(zoom)) return false;
        int shift = zoom - name.Zoom;
        if (shift < -4) return store.Contains(name.Col >> -shift, name.Row >> -shift, zoom);
        int span = Shift(Tiles.TextureSpan, shift), originX = Shift(name.Col, shift), originY = Shift(name.Row, shift);
        if (span > 4) return false;
        for (int row = 0; row < span; row++)
        for (int column = 0; column < span; column++)
            if (!store.Contains(originX + column, originY + row, zoom)) return false;
        return true;
    }

    /// <summary>
    /// A texture's picture at <paramref name="size"/>, what its levels are made from: <see cref="ResizeTo"/>, then
    /// sharpened as <paramref name="name"/>'s kind of texture is (<see cref="Sharpening.StrengthFor"/>). An image already
    /// that size is sharpened in place.
    /// </summary>
    public byte[] PictureAt(byte[] image, int imageSize, int size, TextureName name)
    {
        byte[] picture = ResizeTo(image, imageSize, size);
        Sharpening.Apply(picture, size, size, EncoderWorkers, Sharpening.StrengthFor(name.Zoom), Buffers);
        return picture;
    }

    /// <summary>Stretches a square image to <paramref name="size"/>: bicubic up, box-halving and bicubic down.</summary>
    public byte[] ResizeTo(byte[] image, int imageSize, int size) =>
        imageSize == size ? image
            : imageSize < size ? Images.ResizeBicubic(image, imageSize, imageSize, size, size, EncoderWorkers)
            : Images.Resize(image, imageSize, imageSize, size, size, EncoderWorkers);

    /// <summary>
    /// The top <paramref name="rows"/> rows of <see cref="ResizeTo"/>'s result. Stretching up, only those rows are made
    /// (for X-Plane's header chunk, 32 of a 4096 px level's rows); shrinking is cheap, so the whole picture is made and its top kept.
    /// </summary>
    public byte[] ResizeTop(byte[] image, int imageSize, int size, int rows) =>
        imageSize < size
            ? Images.ResizeBicubicTop(image, imageSize, imageSize, size, size, rows, EncoderWorkers)
            : ResizeTo(image, imageSize, size)[..(size * Math.Clamp(rows, 1, size) * 3)];

    private static int Shift(int value, int shift) => shift >= 0 ? value << shift : value >> -shift;

    /// <summary>Zooms up a missing tile may be made from.</summary>
    private const int MaxParentDepth = 4;

    /// <summary>
    /// A tile no provider has, made from the nearest coarser tile at hand (RAM or the low-zoom base; nothing is
    /// downloaded): its part of that tile, stretched. Never coarser than the base's zoom 13, Bing's coarser zooms being
    /// other imagery. Null when there is none.
    /// </summary>
    private (byte[] Pixels, int Zoom)? FromParent(int x, int y, int zoom)
    {
        for (int depth = 1; depth <= MaxParentDepth && zoom - depth >= TileStore.DefaultMaxZoom; depth++)
        {
            if (tiles.TryGetStored(x >> depth, y >> depth, zoom - depth) is not { } parent) continue;
            return (EnlargeParent(parent, x, y, depth), zoom - depth);
        }
        return null;
    }

    private static byte[] EnlargeParent(byte[] parent, int x, int y, int depth)
    {
        int part = Tiles.TilePx >> depth, mask = (1 << depth) - 1;
        byte[] crop = Crop(parent, Tiles.TilePx, (x & mask) * part, (y & mask) * part, part);
        return Images.ResizeBicubic(crop, part, part, Tiles.TilePx, Tiles.TilePx, 1);
    }

    private async Task<SourceTile> RegionTileAsync(int x, int y, int zoom, FetchTicket ticket, TileStats stats, bool downloadParents)
    {
        try { return await tiles.GetSourceTileAsync(x, y, zoom, ticket, stats).ConfigureAwait(false); }
        catch (TileNotAvailableException failure)
        {
            if (downloadParents && IsMissingTile(failure))
            {
                for (int depth = 1; depth <= MaxParentDepth && zoom - depth >= TileStore.DefaultMaxZoom; depth++)
                {
                    try
                    {
                        byte[] parent = await tiles.GetTileAsync(x >> depth, y >> depth, zoom - depth, ticket, stats).ConfigureAwait(false);
                        return ParentTile(EnlargeParent(parent, x, y, depth), zoom - depth);
                    }
                    catch (TileNotAvailableException ex) when (IsMissingTile(ex)) { }
                }
            }
            else if (FromParent(x, y, zoom) is { } stored)
                return ParentTile(stored.Pixels, stored.Zoom);
            throw;
        }

        static bool IsMissingTile(TileNotAvailableException failure) =>
            failure.InnerException is HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Gone };

        SourceTile ParentTile(byte[] pixels, int parentZoom)
        {
            Interlocked.Increment(ref stats.FromParents);
            Log.Detail($"Tile {zoom}/{x}/{y} has no imagery: made from its zoom {parentZoom} tile");
            return SourceTile.FromRgb(pixels);
        }
    }

    private static byte[] Crop(byte[] tile, int tileSize, int left, int top, int size)
    {
        byte[] part = new byte[size * size * 3];
        for (int y = 0; y < size; y++)
            Buffer.BlockCopy(tile, ((top + y) * tileSize + left) * 3, part, y * size * 3, size * 3);
        return part;
    }

    private async Task CopyTileAsync(int column, int row, int originX, int originY, int zoom, FetchTicket ticket,
        byte[] destination, int width, int tilePx, TileStats stats, bool downloadParents)
    {
        int tileX = originX + column, tileY = originY + row;
        SourceTile tile = await RegionTileAsync(tileX, tileY, zoom, ticket, stats, downloadParents).ConfigureAwait(false);

        // The pixels and their smaller versions take turns in two pooled buffers: a new 192 KB array per tile is a
        // large object, collected only in full collections.
        byte[] full = ArrayPool<byte>.Shared.Rent(Tiles.TileBytes);
        byte[]? half = null;
        try
        {
            tile.CopyPixelsTo(full);
            byte[] pixels = full;
            int px = Tiles.TilePx;
            while (px > tilePx)
            {
                byte[] next = pixels == full ? half ??= ArrayPool<byte>.Shared.Rent(Tiles.TileBytes / 4) : full;
                MipFilter.HalfInto(pixels, px, px, next, 1); // in linear light, as the mip levels below it
                pixels = next;
                px >>= 1;
            }
            int rowBytes = px * 3, left = column * px, top = row * px;
            for (int y = 0; y < px; y++)
                Buffer.BlockCopy(pixels, y * rowBytes, destination, ((top + y) * width + left) * 3, rowBytes);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(full);
            if (half is not null) ArrayPool<byte>.Shared.Return(half);
        }
    }
}
