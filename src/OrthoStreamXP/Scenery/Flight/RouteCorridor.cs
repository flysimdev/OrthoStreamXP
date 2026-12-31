using OrthoGlobalXP.Geo;

namespace OrthoStreamXP.Scenery;

/// <summary>The way between a flight plan's points, along great circles, and the 1° tiles it crosses.</summary>
internal static class RouteCorridor
{
    /// <summary>How far apart the points of a drawn or followed leg are, in degrees of arc (about 5 km).</summary>
    private const double StepDegrees = 0.05;

    /// <summary>The whole way with points every few kilometres: a long leg bends as the aircraft flies it.</summary>
    public static IReadOnlyList<RoutePoint> Follow(IReadOnlyList<RoutePoint> points)
    {
        if (points.Count == 0) return [];
        var way = new List<RoutePoint> { points[0] };
        for (int i = 1; i < points.Count; i++) AddLeg(way, points[i - 1], points[i]);
        return way;
    }

    /// <summary>
    /// The tiles under the way and <paramref name="beside"/> more on every side of them, whether X-Plane has them or not.
    /// Tiles go on across the 180° meridian.
    /// </summary>
    public static IReadOnlySet<TileCoordinate> Tiles(IReadOnlyList<RoutePoint> way, int beside)
    {
        var under = new HashSet<(int Lat, int Lon)>();
        foreach (RoutePoint p in way) under.Add(((int)Math.Floor(p.Lat), (int)Math.Floor(p.Lon)));
        var tiles = new HashSet<TileCoordinate>();
        foreach (var (lat, lon) in under)
            for (int row = Math.Max(-90, lat - beside); row <= Math.Min(89, lat + beside); row++)
            for (int column = lon - beside; column <= lon + beside; column++)
                tiles.Add(new TileCoordinate(row, Wrap(column)));
        return tiles;
    }

    private static int Wrap(int lon) => ((lon + 180) % 360 + 360) % 360 - 180;

    private static void AddLeg(List<RoutePoint> way, RoutePoint from, RoutePoint to)
    {
        var (ax, ay, az) = Vector(from);
        var (bx, by, bz) = Vector(to);
        double angle = Math.Acos(Math.Clamp(ax * bx + ay * by + az * bz, -1, 1)), sine = Math.Sin(angle);
        int steps = (int)Math.Ceiling(angle * 180 / Math.PI / StepDegrees);
        if (sine > 1e-9) // the same point, or its antipode: no way between to follow
            for (int i = 1; i < steps; i++)
            {
                double a = Math.Sin(angle * (steps - i) / steps) / sine, b = Math.Sin(angle * i / steps) / sine;
                double x = a * ax + b * bx, y = a * ay + b * by, z = a * az + b * bz;
                way.Add(new RoutePoint(Math.Atan2(z, Math.Sqrt(x * x + y * y)) * 180 / Math.PI, Math.Atan2(y, x) * 180 / Math.PI));
            }
        way.Add(to);
    }

    private static (double X, double Y, double Z) Vector(RoutePoint p)
    {
        double lat = p.Lat * Math.PI / 180, lon = p.Lon * Math.PI / 180;
        return (Math.Cos(lat) * Math.Cos(lon), Math.Cos(lat) * Math.Sin(lon), Math.Sin(lat));
    }
}
