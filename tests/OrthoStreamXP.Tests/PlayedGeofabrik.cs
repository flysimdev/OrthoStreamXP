using System.Net;
using OrthoGlobalXP.Geo;

namespace OrthoStreamXP.Tests;

/// <summary>Geofabrik with one region around Wrocław, whose map is of <see cref="Date"/>.</summary>
internal sealed class PlayedGeofabrik : HttpMessageHandler
{
    private const string Index = """
        {"features":[{"properties":{"id":"west","parent":"poland","urls":{"pbf":"https://example.org/west-latest.osm.pbf"}},"geometry":{"type":"Polygon","coordinates":[[[14,49],[19,49],[19,55],[14,55],[14,49]]]}}]}
        """;

    public static DateTimeOffset Date { get; } = new(2026, 12, 26, 0, 28, 16, TimeSpan.Zero);

    public bool Fails { get; set; }

    /// <summary>Of the region's map.</summary>
    public int Downloads { get; private set; }

    /// <summary>Puts world objects into Custom Scenery, made from maps so many days older than <see cref="Date"/>.</summary>
    public static void WriteBuilt(TempTree tree, string xplane, params (TileCoordinate Tile, int Days)[] tiles)
    {
        string package = $"{xplane}/Custom Scenery/OrthoLife_Buildings";
        foreach (var (tile, _) in tiles) tree.WriteText($"{package}/Earth nav data/{tile.FolderName}/{tile.Name}.dsf", "");
        tree.WriteText($"{package}/ortholife.json", "{" + string.Join(",", tiles.Select(t =>
            $$"""
            "{{t.Tile.Name}}": { "Dsf": "", "Recipe": "", "Rules": null, "Map": "", "Extracts": ["west-latest.osm.pbf {{Date.UtcDateTime.AddDays(-t.Days):O}}"] }
            """)) + "}");
    }

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Fails) throw new HttpRequestException("No such host is known.");
        bool isIndex = request.RequestUri!.AbsolutePath.EndsWith(".json", StringComparison.Ordinal);
        if (!isIndex && request.Method != HttpMethod.Head) Downloads++;
        var content = new StringContent(isIndex ? Index : "");
        content.Headers.LastModified = Date;
        if (!isIndex) content.Headers.ContentLength = 180_000_000;
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(Send(request, cancellationToken));
}
