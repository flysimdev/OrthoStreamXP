using System.Text.Json;

namespace OrthoStreamXP.Setup;

/// <summary>
/// The newest release of each add-on's repository, from GitHub's API (its latest full release, never a pre-release or a
/// draft) with its first zip. GitHub answers 60 such questions an hour without signing in, so the answers are kept beside
/// the settings for an hour, and a repository GitHub does not answer for keeps the release known before.
/// </summary>
internal sealed class AddonReleases(HttpClient http, string cacheFile)
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(1), RequestTimeout = TimeSpan.FromSeconds(30);
    private static readonly JsonSerializerOptions CacheJson = new() { WriteIndented = true };

    /// <summary>The newest release by repository; a repository with no release (or none known) is missing.</summary>
    public async Task<IReadOnlyDictionary<string, AddonRelease>> LoadAsync(IReadOnlyCollection<string> repositories, bool refresh, CancellationToken cancel)
    {
        Dictionary<string, AddonRelease> kept = ReadCache();
        bool fresh = !refresh && File.Exists(cacheFile) && DateTime.UtcNow - File.GetLastWriteTimeUtc(cacheFile) < MaxAge;
        // One kept without its notes is from a version that did not keep them: asked for again.
        if (fresh && repositories.All(r => kept.GetValueOrDefault(r)?.Notes is not null)) return kept;
        var found = new Dictionary<string, AddonRelease>(StringComparer.OrdinalIgnoreCase);
        bool answered = false;
        foreach (string repository in repositories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (await LatestAsync(repository, cancel).ConfigureAwait(false) is { } release) found[repository] = release;
                answered = true;
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or OperationCanceledException && !cancel.IsCancellationRequested)
            {
                string known = "";
                if (kept.TryGetValue(repository, out AddonRelease? older))
                {
                    found[repository] = older;
                    known = $"; release {older.Version} known before is offered";
                }
                Log.Warning($"The newest release of {repository} could not be read from GitHub ({ex.Message}){known}");
            }
        }
        if (answered) WriteCache(found);
        return found;
    }

    /// <returns>Null when the repository has no full release with a zip (GitHub answers 404 for none).</returns>
    private async Task<AddonRelease?> LatestAsync(string repository, CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(RequestTimeout);
        using HttpResponseMessage response = await http.GetAsync(new Uri($"https://api.github.com/repos/{repository}/releases/latest"), timeout.Token)
            .ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return ParseLatest(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
    }

    /// <summary>A release of GitHub's API: its tag, its notes and its first usable zip; null when it carries no zip.</summary>
    /// <exception cref="JsonException">The text is not JSON.</exception>
    internal static AddonRelease? ParseLatest(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement release = doc.RootElement;
        if (release.ValueKind != JsonValueKind.Object || !release.TryGetProperty("tag_name", out JsonElement tag) || tag.GetString() is not { Length: > 0 } version)
            return null;
        if (!release.TryGetProperty("assets", out JsonElement assets) || assets.ValueKind != JsonValueKind.Array) return null;
        string notes = release.TryGetProperty("body", out JsonElement body) && body.ValueKind == JsonValueKind.String ? body.GetString() ?? "" : "";
        foreach (JsonElement asset in assets.EnumerateArray())
        {
            string name = asset.TryGetProperty("name", out JsonElement n) ? n.GetString() ?? "" : "";
            if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
            var zip = new MeshAsset(name,
                asset.TryGetProperty("browser_download_url", out JsonElement u) ? u.GetString() ?? "" : "",
                asset.TryGetProperty("size", out JsonElement s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : -1);
            if (zip.IsUsable) return new AddonRelease(version, zip, notes);
        }
        return null;
    }

    private Dictionary<string, AddonRelease> ReadCache()
    {
        try
        {
            if (File.Exists(cacheFile)
                && JsonSerializer.Deserialize<Dictionary<string, AddonRelease>>(File.ReadAllText(cacheFile)) is { } kept)
                return new Dictionary<string, AddonRelease>(kept.Where(k => k.Value?.Zip?.IsUsable == true), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
        {
            // A damaged copy: asked for again.
        }
        return new Dictionary<string, AddonRelease>(StringComparer.OrdinalIgnoreCase);
    }

    private void WriteCache(Dictionary<string, AddonRelease> releases)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
            AtomicFile.Write(cacheFile, JsonSerializer.SerializeToUtf8Bytes(releases, CacheJson));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Could not keep the add-ons' releases: {ex.Message}");
        }
    }
}
