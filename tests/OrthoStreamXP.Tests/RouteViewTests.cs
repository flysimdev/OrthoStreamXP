using OrthoStreamXP.Gui;
using OrthoStreamXP.Tuning;

namespace OrthoStreamXP.Tests;

public sealed class RouteViewTests
{
    [Fact]
    public void A_report_without_positions_has_no_bounds()
    {
        var report = new FlightReport(default, default, "", [new(0, null, null, null, 0, 0, 0, 0)]);
        Assert.Null(RouteView.For(report));
    }

    [Fact]
    public void A_parked_aircraft_gets_a_minimum_view_with_the_map_aspect_ratio()
    {
        var report = new FlightReport(default, default, "", [new(0, 60, 15, 0, 0, 0, 0, 0)]);
        var bounds = RouteView.For(report)!.Value;

        Assert.Equal(60, (bounds.South + bounds.North) / 2, 8);
        Assert.Equal(15, (bounds.West + bounds.East) / 2, 8);
        Assert.Equal(0.25, bounds.North - bounds.South, 8);
        Assert.Equal(RouteView.Width / RouteView.Height,
            (bounds.East - bounds.West) * Math.Cos(Math.PI / 3) / (bounds.North - bounds.South), 8);
    }

    [Fact]
    public void An_east_west_route_gets_a_margin_at_both_ends()
    {
        var report = new FlightReport(default, default, "",
            [new(0, 0, -2, 0, 0, 0, 0, 0), new(60, 0, 2, 0, 0, 0, 0, 0)]);
        var bounds = RouteView.For(report)!.Value;

        Assert.Equal(-2.5, bounds.West, 8);
        Assert.Equal(2.5, bounds.East, 8);
    }
}
