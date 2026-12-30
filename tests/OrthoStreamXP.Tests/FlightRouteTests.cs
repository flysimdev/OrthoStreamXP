using System.Net;
using System.Text;
using OrthoGlobalXP.Geo;
using OrthoStreamXP.Gui;
using OrthoStreamXP.Scenery;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Tests;

/// <summary>Picking the tiles to build along a SimBrief flight plan: reading the plan, the corridor and what is picked.</summary>
public sealed class FlightRouteTests : IDisposable
{
    private const string Ofp = """
        {"fetch":{"status":"Success"},"params":{"time_generated":"1798650000"},
         "origin":{"icao_code":"EDDH","pos_lat":"53.63","pos_long":"9.99"},
         "destination":{"icao_code":"EDDM","pos_lat":"48.35","pos_long":"11.79"},
         "navlog":{"fix":[{"ident":"AAA","pos_lat":"51.5","pos_long":"10.5"},"junk",{"ident":"EDDM","pos_lat":"48.35","pos_long":"11.79"}]}}
        """;

    private readonly TempTree _tree = new();

    public void Dispose() => _tree.Dispose();

    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public Uri? Asked { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private BuildSceneryViewModel Model(HttpClient http) => new(new MountController(), () => null, () => _tree.Root, _ => { },
        new SceneryBuildPreferencesStore(_tree.PathOf("scenery-build.json")), http: http);

    private static IEnumerable<TileCoordinate> Germany() =>
        from lat in Enumerable.Range(47, 8) from lon in Enumerable.Range(6, 9) select new TileCoordinate(lat, lon);

    [Theory]
    [InlineData("pilot", "username=pilot")]
    [InlineData(" 123456 ", "userid=123456")]
    [InlineData("a b&c", "username=a%20b%26c")]
    public void SimBrief_is_asked_by_username_or_Pilot_ID(string user, string query) =>
        Assert.Equal($"https://www.simbrief.com/api/xml.fetcher.php?{query}&json=1", SimBriefClient.UrlFor(user).AbsoluteUri);

    [Fact]
    public void The_plan_has_the_airports_and_the_fixes_in_order()
    {
        FlightPlan plan = SimBriefClient.Parse(Ofp).Plan!;

        Assert.Equal("EDDH → EDDM", plan.Name);
        Assert.Equal([new(53.63, 9.99), new(51.5, 10.5), new(48.35, 11.79), new(48.35, 11.79)], plan.Points);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1798650000), plan.Generated);
    }

    [Theory]
    [InlineData("""{"fetch":{"status":"Error: Unknown UserID"}}""", "Unknown UserID")]
    [InlineData("""{"fetch":"Success"}""", "could not be read")]
    [InlineData("""["no", "object"]""", "could not be read")]
    [InlineData("<html>", "could not be read")]
    [InlineData("""{"fetch":{"status":"Success"},"origin":"EDDM"}""", "no departure")]
    [InlineData("""{"origin":{"pos_lat":"48.3","pos_long":"11.7"},"destination":""}""", "no arrival")]
    public void An_answer_without_a_plan_says_why(string json, string why)
    {
        SimBriefAnswer answer = SimBriefClient.Parse(json);
        Assert.Null(answer.Plan);
        Assert.Contains(why, answer.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_problem_never_holds_the_username()
    {
        using var handler = new StubHandler(HttpStatusCode.BadRequest, """{"fetch":{"status":"Error: no user SecretPilot"}}""");
        using var http = new HttpClient(handler);
        SimBriefAnswer answer = await new SimBriefClient(http).FetchAsync("secretpilot", TestContext.Current.CancellationToken);
        Assert.DoesNotContain("secretpilot", answer.Problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_corridor_covers_the_whole_way_without_gaps()
    {
        IReadOnlyList<RoutePoint> way = RouteCorridor.Follow([new(53.63, 9.99), new(32.01, 34.89)]); // Hamburg - Tel Aviv
        IReadOnlySet<TileCoordinate> under = RouteCorridor.Tiles(way, 0), wide = RouteCorridor.Tiles(way, 1);

        Assert.Contains(new TileCoordinate(53, 9), under);
        Assert.Contains(new TileCoordinate(32, 34), under);
        // Each tile touches another one: no gap anywhere on the way.
        Assert.All(under, t => Assert.Contains(under, o => o != t && Math.Abs(o.Lat - t.Lat) <= 1 && Math.Abs(o.Lon - t.Lon) <= 1));
        Assert.All(Enumerable.Range(32, 22), lat => Assert.Contains(under, t => t.Lat == lat));
        Assert.Superset(under.ToHashSet(), wide.ToHashSet());
        Assert.Contains(new TileCoordinate(54, 8), wide);
    }

    [Fact]
    public void A_long_leg_follows_the_great_circle()
    {
        IReadOnlyList<RoutePoint> way = RouteCorridor.Follow([new(50, 0), new(50, -90)]);
        Assert.InRange(way.Max(p => p.Lat), 59, 60); // it bends north, not along the parallel
    }

    [Fact]
    public void The_corridor_goes_on_across_the_180_meridian()
    {
        IReadOnlySet<TileCoordinate> tiles = RouteCorridor.Tiles(RouteCorridor.Follow([new(0.5, 178.5), new(0.5, -178.5)]), 1);
        Assert.Equal(6 * 3, tiles.Count); // 177..179 and -180..-178
        Assert.All(tiles, t => Assert.InRange(t.Lon, -180, 179));
    }

    [Fact]
    public async Task The_route_is_picked_in_place_of_the_tiles_picked_before()
    {
        using var handler = new StubHandler(HttpStatusCode.OK, Ofp);
        using var http = new HttpClient(handler);
        BuildSceneryViewModel model = Model(http);
        model.Map.SetAvailable(Germany());
        model.Map.Select([new TileCoordinate(47, 6)], true);
        Assert.False(model.FlightRoute!.Pick.CanExecute(null)); // no username yet
        model.FlightRoute.User = "pilot";
        model.FlightRoute.Beside = 0;
        Assert.True(model.FlightRoute.Pick.CanExecute(null));

        await model.FlightRoute.PickAsync();

        Assert.Equal("?username=pilot&json=1", handler.Asked!.Query);
        Assert.DoesNotContain(new TileCoordinate(47, 6), model.Map.Selected);
        Assert.Contains(new TileCoordinate(53, 9), model.Map.Selected);
        Assert.Contains(new TileCoordinate(48, 11), model.Map.Selected);
        Assert.NotEmpty(model.FlightRoute.Way!);
        Assert.StartsWith("EDDH → EDDM", model.FlightRoute.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(model.BuildLog, line => line.Contains("pilot", StringComparison.Ordinal));
        // Kept for the next start.
        var saved = new SceneryBuildPreferencesStore(_tree.PathOf("scenery-build.json")).Load();
        Assert.Equal(("pilot", 0), (saved.SimBriefUser, saved.RouteTilesBeside));
    }

    [Fact]
    public async Task Built_tiles_are_left_out_and_with_all_built_the_picks_stay()
    {
        using var handler = new StubHandler(HttpStatusCode.OK, Ofp);
        using var http = new HttpClient(handler);
        var tools = new WorldObjectsTools(new SceneryObjectsPreferencesStore(_tree.PathOf("scenery-objects.json")), _tree.PathOf("downloads"),
            new SceneryObjectsWorker("missing.exe")) { Http = new PlayedGeofabrik() };
        var model = new BuildSceneryViewModel(new MountController(), () => _tree.Root, () => _tree.Root, _ => { },
            new SceneryBuildPreferencesStore(_tree.PathOf("scenery-build.json")), tools, http) { BuildObjects = true, BuildPhotos = false };
        TileCoordinate north = new(53, 9), south = new(48, 11), other = new(47, 6);
        model.Map.SetAvailable([north, south, other]);
        model.FlightRoute!.User = "pilot";
        PlayedGeofabrik.WriteBuilt(_tree, ".", (north, 1));

        await model.FlightRoute.PickAsync();
        Assert.Equal([south], model.Map.Selected);
        Assert.EndsWith("1 tile picked, 1 built already.", model.FlightRoute.Text, StringComparison.Ordinal);

        model.Map.ClearSelection();
        model.Map.Select([other], true);
        PlayedGeofabrik.WriteBuilt(_tree, ".", (north, 1), (south, 1));
        await model.FlightRoute.PickAsync();
        Assert.Equal([other], model.Map.Selected);
        Assert.Contains("nothing to build", model.FlightRoute.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_plan_the_picks_stay_and_the_page_says_why()
    {
        using var handler = new StubHandler(HttpStatusCode.BadRequest, """{"fetch":{"status":"Error: Unknown UserID"}}""");
        using var http = new HttpClient(handler);
        BuildSceneryViewModel model = Model(http);
        model.Map.SetAvailable(Germany());
        model.Map.Select([new TileCoordinate(47, 6)], true);
        model.FlightRoute!.User = "nobody";

        await model.FlightRoute.PickAsync();

        Assert.Equal("No flight plan: Unknown UserID.", model.FlightRoute.Text);
        Assert.Single(model.Map.Selected);
        Assert.Null(model.FlightRoute.Way);
    }
}
