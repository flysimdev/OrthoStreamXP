using System.Net;
using OrthoGlobalXP.Geo;
using OrthoGlobalXP.Regions;
using OrthoStreamXP.Gui;
using OrthoStreamXP.Setup;
using OrthoStreamXP.Textures;
using SkiaSharp;

namespace OrthoStreamXP.Tests;

/// <summary>Custom map sources and hybrid map layers in orthostreamxp.ini and TileSource.</summary>
public sealed class CustomMapSourcesTests : IDisposable
{
    private readonly TempTree _tree = new();

    public void Dispose() => _tree.Dispose();

    [Fact]
    public void Custom_sources_parse_validate_and_round_trip()
    {
        CustomMapSource[] sources =
        [
            new CustomMapSource("Custom Source 1", "https://tiles.example.com/{z}/{x}/{y}.png"),
            new CustomMapSource("Quadkey Alt", "https://q.example.com/a{q}.jpg?s={s}"),
        ];

        string serialized = CustomMapSources.FormatSources(sources);
        IReadOnlyList<CustomMapSource> parsed = CustomMapSources.ParseSources(serialized);

        Assert.Equal(sources, parsed);
        Assert.Null(CustomMapSources.ValidateSource("Valid Name", "http://localhost:8080/{z}/{x}/{y}.jpg"));
        Assert.NotNull(CustomMapSources.ValidateSource("", "https://example.com/{z}/{x}/{y}.png"));
        Assert.NotNull(CustomMapSources.ValidateSource("bing", "https://example.com/{z}/{x}/{y}.png"));
        Assert.NotNull(CustomMapSources.ValidateSource("Bad|Name", "https://example.com/{z}/{x}/{y}.png"));
        Assert.NotNull(CustomMapSources.ValidateSource("NoPlaceholders", "https://example.com/static.png"));
        Assert.NotNull(CustomMapSources.ValidateSource("BadScheme", "ftp://example.com/{z}/{x}/{y}.png"));
        Assert.Throws<SettingsException>(() => CustomMapSources.ParseSources("Dup|https://a.com/{z}/{x}/{y}.png;dup|https://b.com/{z}/{x}/{y}.png"));
    }

    [Fact]
    public void Regional_overrides_parse_and_round_trip_with_Natural_Earth_catalog()
    {
        Region saudi = RegionCatalog.All.First(r => r.Kind == RegionKind.Country && r.Name == "Saudi Arabia");
        Region poland = RegionCatalog.All.First(r => r.Kind == RegionKind.Country && r.Name == "Poland");

        RegionalOverride[] rules =
        [
            new RegionalOverride(saudi, "Custom Source 1", new HashSet<TileCoordinate>(saudi.Tiles)),
            new RegionalOverride(poland, "geoportal", new HashSet<TileCoordinate>(poland.Tiles)),
        ];

        string serialized = CustomMapSources.FormatOverrides(rules);
        IReadOnlyList<RegionalOverride> parsed = CustomMapSources.ParseOverrides(serialized);

        Assert.Equal(2, parsed.Count);
        Assert.Equal("Saudi Arabia", parsed[0].Region.Name);
        Assert.Equal("Custom Source 1", parsed[0].Providers);
        Assert.Contains(new TileCoordinate(24, 46), parsed[0].Tiles); // Riyadh
        Assert.Equal("Poland", parsed[1].Region.Name);
        Assert.Equal("geoportal", parsed[1].Providers);

        Assert.Throws<SettingsException>(() => CustomMapSources.ParseOverrides("Country|Atlantis|Ocean|bing"));
    }

    [Fact]
    public void Hybrid_layers_compact_tiles_and_preserve_legacy_and_manual_layers()
    {
        var tiles = new HashSet<TileCoordinate>
        {
            new(24, 45),
            new(24, 46),
            new(24, 47),
            new(-23, -46),
            new(-23, -45),
        };
        var layers = new[]
        {
            new HybridLayer("Painted Arabia", "#F58231", true, "Google Maps", tiles),
            new HybridLayer("Hidden Layer", "#00B4D8", false, "esri", new HashSet<TileCoordinate> { new(51, 0) }),
        };

        string formatted = CustomMapSources.FormatLayers(layers);
        Assert.Contains("+24+045..+047", formatted, StringComparison.Ordinal);
        Assert.Contains("-23-046..-045", formatted, StringComparison.Ordinal);

        IReadOnlyList<HybridLayer> parsed = CustomMapSources.ParseLayers(formatted);
        Assert.Equal(2, parsed.Count);
        Assert.Equal("Painted Arabia", parsed[0].Name);
        Assert.Equal("#F58231", parsed[0].ColorHex);
        Assert.True(parsed[0].IsVisible);
        Assert.Equal(tiles, parsed[0].Tiles);
        Assert.False(parsed[1].IsVisible);

        // Mixed legacy + Layer syntax
        IReadOnlyList<HybridLayer> mixed = CustomMapSources.ParseLayers($"Country|Saudi Arabia|Western Asia|Google Maps;{formatted}");
        Assert.Equal(3, mixed.Count);
        Assert.Contains(new TileCoordinate(24, 46), mixed[0].Tiles);
    }

    [Fact]
    public void MountSettings_orders_visible_layers_by_priority_and_ignores_hidden_layers()
    {
        string source = _tree.PathOf("MyPackage");
        Directory.CreateDirectory(Path.Join(source, "Earth nav data"));
        string cache = _tree.PathOf("Cache");
        string mount = _tree.PathOf("Mount");

        SettingValues hybridValues = TestSettings.Of(
            $"source = {source}",
            $"cache = {cache}",
            $"mountpoint = {mount}",
            "custom-sources = Custom Source 1|https://tiles.example.com/{z}/{x}/{y}.png",
            "regional-providers = Layer|Hidden|#00B4D8|0|esri|+51+000;Layer|Saudi Manual|#F58231|1|Custom Source 1|+24+046",
            "texture-provider = bing,esri");

        MountSettings hybrid = MountSettings.FromValues(hybridValues, console: false);
        Assert.NotNull(hybrid.Providers);
        Assert.Equal(["Custom Source 1", "bing", "esri"], hybrid.Providers.Select(p => p.Name));

        var (riyadhX, riyadhY) = Tiles.LatLonToTile(24.71, 46.67, 14);
        var (londonX, londonY) = Tiles.LatLonToTile(51.50, -0.12, 14);
        Assert.True(hybrid.Providers[0].Covers(riyadhX, riyadhY, 14));
        Assert.False(hybrid.Providers[0].Covers(londonX, londonY, 14));
        Assert.True(hybrid.Providers[1].Covers(londonX, londonY, 14));
    }

    [Fact]
    public async Task TileSource_uses_regional_custom_provider_inside_region_and_global_fallback_outside()
    {
        var requestedHosts = new List<string>();
        byte[] validPng = CreateValidPngTile();
        using var handler = new StubTileHandler(uri =>
        {
            lock (requestedHosts) requestedHosts.Add(uri.Host);
            return validPng;
        });

        Region saudi = RegionCatalog.All.First(r => r.Kind == RegionKind.Country && r.Name == "Saudi Arabia");
        var providers = new List<ImageryProvider>
        {
            new("SaudiCustom", "https://custom-saudi.example.test/{z}/{x}/{y}.png", new HashSet<TileCoordinate>(saudi.Tiles)),
            new("GlobalFallback", "https://global-default.example.test/{z}/{x}/{y}.png"),
        };

        using var tileSource = new TileSource(providers, downloadWorkers: 2, handler: handler);
        var stats = new TileStats();

        var (riyadhX, riyadhY) = Tiles.LatLonToTile(24.71, 46.67, 14);
        await tileSource.GetTileAsync(riyadhX, riyadhY, 14, priority: true, stats);

        var (londonX, londonY) = Tiles.LatLonToTile(51.50, -0.12, 14);
        await tileSource.GetTileAsync(londonX, londonY, 14, priority: true, stats);

        Assert.Equal(["custom-saudi.example.test", "global-default.example.test"], requestedHosts);
    }

    [Fact]
    public void SettingNames_maps_new_keys_without_changing_existing_order()
    {
        IReadOnlyList<string> names = SettingNames.Of(["regional-providers", "texture-provider", "custom-sources"]);
        Assert.Equal(["Where the pictures come from", "Custom map sources", "Hybrid Map"], names);
    }

    private static byte[] CreateValidPngTile()
    {
        using var bitmap = new SKBitmap(256, 256, SKColorType.Rgba8888, SKAlphaType.Opaque);
        bitmap.Erase(new SKColor(60, 120, 80));
        using SKData data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private sealed class StubTileHandler(Func<Uri, byte[]> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            byte[] payload = respond(request.RequestUri!);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            return Task.FromResult(response);
        }
    }
}