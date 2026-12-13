using System.Text.Json;
using System.Text.RegularExpressions;

namespace OrthoStreamXP.Setup;

/// <summary>
/// The plugins and liveries the Add-ons page offers: <c>catalog.json</c> of FlySimDev's add-ons repository, read from its
/// main branch (no GitHub API call, so no hourly limit), with the cards' pictures beside it. Adding an add-on is an edit of
/// that file, not a new version of OrthoStreamXP. The list is kept beside the settings, asked for again at most every hour,
/// and stands in when GitHub does not answer.
/// <code>
/// { "schema": 1, "addons": [
///   { "id": "trimspeedxp", "kind": "plugin", "name": "TrimSpeedXP", "summary": "...",
///     "repository": "flysimdev/TrimSpeedXP", "folder": "TrimSpeedXP", "picture": "images/trimspeedxp.png" },
///   { "id": "c172-example", "kind": "livery", "name": "...", "summary": "...", "repository": "flysimdev/...",
///     "folder": "Example livery", "aircraft": "Laminar Research/Cessna 172 SP", "acf": "Cessna_172SP.acf" } ] }
/// </code>
/// </summary>
internal sealed partial class AddonCatalog(HttpClient http, string cacheFile)
{
    public const string Repository = "flysimdev/xplane-addons";
    public const string ProjectPage = "https://github.com/" + Repository;
    /// <summary>The repository's files on its main branch: the catalog, and the pictures named relative to it.</summary>
    public static readonly Uri FilesBase = new("https://raw.githubusercontent.com/" + Repository + "/main/");
    /// <summary>The catalog's format this version reads; a newer one is left alone until the program is updated.</summary>
    public const int Schema = 1;
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(1), RequestTimeout = TimeSpan.FromSeconds(30);

    [GeneratedRegex(@"^[a-z0-9][a-z0-9._-]*$")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"^[A-Za-z0-9-]+/[A-Za-z0-9._-]+$")]
    private static partial Regex RepositoryPattern();

    /// <summary>The add-ons, from the list kept when it is recent (unless <paramref name="refresh"/>), else from GitHub.</summary>
    /// <exception cref="IOException">GitHub did not answer and no list was kept before.</exception>
    public async Task<IReadOnlyList<Addon>> LoadAsync(bool refresh, CancellationToken cancel)
    {
        bool fresh = !refresh && File.Exists(cacheFile) && DateTime.UtcNow - File.GetLastWriteTimeUtc(cacheFile) < MaxAge;
        if (fresh && ReadCache() is { } kept) return kept;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(RequestTimeout);
            using HttpResponseMessage response = await http.GetAsync(new Uri(FilesBase, "catalog.json"), timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            string json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            IReadOnlyList<Addon> addons = Parse(json);
            WriteCache(json);
            return addons;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or OperationCanceledException && !cancel.IsCancellationRequested)
        {
            if (ReadCache() is { } older)
            {
                Log.Warning($"The add-ons catalog could not be read from {Repository} ({ex.Message}); the list kept from before is used");
                return older;
            }
            throw new IOException($"The list of add-ons could not be read from GitHub: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// The add-ons of a catalog, in its order. An entry that cannot be used (a folder or aircraft that is not a plain
    /// relative path, a picture that is not HTTPS, an id met before) is left out and logged; a catalog of another
    /// <see cref="Schema"/> gives none.
    /// </summary>
    /// <exception cref="JsonException">The text is not JSON.</exception>
    internal static IReadOnlyList<Addon> Parse(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        var found = new List<Addon>();
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schema", out JsonElement schema)
            || schema.ValueKind != JsonValueKind.Number || schema.GetInt32() != Schema)
        {
            Log.Info("The add-ons catalog is in a format this version does not read; update OrthoStreamXP to see it");
            return found;
        }
        if (!root.TryGetProperty("addons", out JsonElement addons) || addons.ValueKind != JsonValueKind.Array) return found;
        foreach (JsonElement entry in addons.EnumerateArray())
        {
            Addon? addon = null;
            try
            {
                addon = Entry(entry);
            }
            catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException or UriFormatException)
            {
                // A value missing or of the wrong kind: the entry is left out below.
            }
            if (addon is not null && found.TrueForAll(a => a.Id != addon.Id)) found.Add(addon);
            else Log.Warning($"The add-on '{Text(entry, "id")}' of the catalog is left out: the entry cannot be used");
        }
        return found;
    }

    private static Addon? Entry(JsonElement e)
    {
        string id = Text(e, "id"), name = Text(e, "name"), repository = Text(e, "repository"), folder = Text(e, "folder");
        AddonKind? kind = Text(e, "kind") switch
        {
            "plugin" => AddonKind.Plugin,
            "livery" => AddonKind.Livery,
            _ => null,
        };
        string? aircraft = e.TryGetProperty("aircraft", out JsonElement a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null;
        string? picture = e.TryGetProperty("picture", out JsonElement p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
        string? acf = e.TryGetProperty("acf", out JsonElement f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
        bool usable = kind is not null && IdPattern().IsMatch(id) && name.Length > 0 && RepositoryPattern().IsMatch(repository)
                      && IsPlainName(folder) && (kind == AddonKind.Plugin ? aircraft is null && acf is null : aircraft is not null && IsRelativePath(aircraft))
                      && (acf is null || (IsPlainName(acf) && acf.EndsWith(".acf", StringComparison.OrdinalIgnoreCase)));
        if (!usable) return null;
        Uri? pictureUri = null;
        if (!string.IsNullOrEmpty(picture))
        {
            pictureUri = Uri.TryCreate(picture, UriKind.Absolute, out Uri? absolute) ? absolute
                : IsRelativePath(picture) ? new Uri(FilesBase, picture) : null;
            if (pictureUri?.Scheme != Uri.UriSchemeHttps) return null;
        }
        return new Addon(id, kind!.Value, name, Text(e, "summary"), repository, folder, aircraft?.Replace('\\', '/'), pictureUri, acf);
    }

    private static string Text(JsonElement e, string property) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(property, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>One folder or file name: no separator, no drive, nothing Windows refuses, not '.' or '..'.</summary>
    internal static bool IsPlainName(string name) =>
        name.Length > 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name.Trim('.', ' ').Length > 0 && name == name.Trim();

    /// <summary>Folders below another one: plain names joined by '/' (or '\').</summary>
    internal static bool IsRelativePath(string path) => path.Split('/', '\\').All(IsPlainName);

    private IReadOnlyList<Addon>? ReadCache()
    {
        try
        {
            return File.Exists(cacheFile) ? Parse(File.ReadAllText(cacheFile)) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void WriteCache(string json)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
            AtomicFile.Write(cacheFile, System.Text.Encoding.UTF8.GetBytes(json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Could not keep the add-ons catalog: {ex.Message}");
        }
    }
}
