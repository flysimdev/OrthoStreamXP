using OrthoGlobalXP.Airports;
using OrthoStreamXP.Gui;

namespace OrthoStreamXP.Tests;

/// <summary>The airports the Build Scenery map names.</summary>
public sealed class MapAirportsTests
{
    [Fact]
    public void Runways_of_one_airport_make_one_box()
    {
        Runway north = new("LFPG", 49.02, 2.51, 49.03, 2.56), south = new("LFPG", 49.00, 2.55, 49.01, 2.61), other = new("LFPB", 48.97, 2.43, 48.95, 2.44);

        TileMapView.Airport[] airports = [.. TileMapView.AirportsOf([north, other, south, new Runway("", 48, 2, 48.01, 2)])];

        Assert.Equal(["LFPG", "LFPB"], airports.Select(a => a.Code));
        Assert.Equal((2.51, 49.00, 2.61, 49.03), (airports[0].West, airports[0].South, airports[0].East, airports[0].North));
        Assert.Equal(Math.Max(north.LengthM, south.LengthM), airports[0].LongestM);
    }

    [Theory]
    [InlineData("LFPG", true)]
    [InlineData("NK39", false)]
    [InlineData("XLF001A", false)]
    [InlineData("1B9", false)]
    public void Icao_codes_are_four_letters(string code, bool icao) =>
        Assert.Equal(icao, new TileMapView.Airport(code, 0, 0, 0, 0, 0).HasIcaoCode);
}
