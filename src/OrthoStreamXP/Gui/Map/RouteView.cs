using OrthoStreamXP.Setup;
using OrthoStreamXP.Tuning;

namespace OrthoStreamXP.Gui;

/// <summary>
/// The piece of the globe the route map shows: the route with a margin, at least about 20 km across (a parked aircraft
/// shows its surroundings), in the map's proportions; longitudes narrowed by the cosine of the latitude, as on a map.
/// </summary>
internal static class RouteView
{
    /// <summary>The route map's size, fixed so its picture is made once at the right proportions.</summary>
    public const double Width = 300, Height = 170;

    public static GeoBounds? For(FlightReport report)
    {
        var points = report.Positions.ToList();
        if (points.Count == 0) return null;
        double south = points.Min(p => p.Lat!.Value), north = points.Max(p => p.Lat!.Value);
        double west = points.Min(p => p.Lon!.Value), east = points.Max(p => p.Lon!.Value);
        double midLat = (south + north) / 2, midLon = (west + east) / 2, squeeze = Math.Cos(midLat * Math.PI / 180);
        double aspect = Width / Height;
        double spanLat = Math.Max(Math.Max(north - south, (east - west) * squeeze / aspect), 0.2) * 1.25;
        double spanLon = spanLat * aspect / squeeze;
        return new GeoBounds(midLat - spanLat / 2, midLon - spanLon / 2, midLat + spanLat / 2, midLon + spanLon / 2);
    }
}
