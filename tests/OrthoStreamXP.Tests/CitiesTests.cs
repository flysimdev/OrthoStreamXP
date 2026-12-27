using Avalonia;
using OrthoStreamXP.Gui;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Tests;

public sealed class CitiesTests
{
    [Fact]
    public void Embedded_cities_keep_population_order_and_inclusive_edges()
    {
        City[] cities = Cities.In(new GeoBounds(-90, -180, 90, 180)).ToArray();
        Assert.Equal("Tokyo", cities[0].Name);
        Assert.Equal(cities.OrderByDescending(city => city.Population), cities);
        City edge = cities[0];
        Assert.Equal(edge, Assert.Single(Cities.In(new GeoBounds(edge.Lat, edge.Lon, edge.Lat, edge.Lon))));
    }

    [Fact]
    public void Name_boxes_reject_touching_and_off_map_but_honor_the_routes_budget()
    {
        var origin = new Rect(0, 0, 8, 8);
        Assert.True(Cities.Overlap(origin, new Rect(8, 4, 3, 3)));
        Assert.False(Cities.Overlap(origin, new Rect(8.1, 4, 3, 3)));
        var bounds = new GeoBounds(-90, -180, 90, 180);
        City[] cities = Cities.In(bounds).Take(12).ToArray();
        Point At(double lat, double lon)
        {
            int index = Array.FindIndex(cities, city => city.Lat == lat && city.Lon == lon);
            return index switch
            {
                -1 => new Point(-30, 20),
                0 => new Point(10, 20),
                1 => new Point(42, 20), // Touches the first box at x=38.
                _ => new Point(50 * index, 20),
            };
        }
        IReadOnlyList<CityLabel> labels = Cities.Place(bounds, At, _ => new Size(20, 10), 800, 40, max: 8);
        Assert.Equal(8, labels.Count);
        Assert.Equal(cities[0].Name, labels[0].Name);
        Assert.DoesNotContain(labels, label => label.Name == cities[1].Name);
        Assert.Empty(Cities.Place(bounds, (_, _) => new Point(0, 0), _ => new Size(20, 10), 100, 40));
    }
}
