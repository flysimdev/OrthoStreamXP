namespace OrthoStreamXP.Scenery;

/// <summary>An airport of a flight plan.</summary>
internal sealed record FlightAirport(string Icao, double Lat, double Lon);

/// <summary>A point on the way, in degrees.</summary>
internal readonly record struct RoutePoint(double Lat, double Lon);

/// <summary>The latest SimBrief flight plan as far as the scenery goes: the airports and the route between them.</summary>
/// <param name="Fixes">The navlog's points in order, without the departure.</param>
/// <param name="Generated">When the pilot generated it; null when the plan does not say.</param>
internal sealed record FlightPlan(FlightAirport Origin, FlightAirport Destination, IReadOnlyList<RoutePoint> Fixes, DateTimeOffset? Generated = null)
{
    /// <summary>"EDDH → LLBG", as the window and the log name the flight.</summary>
    public string Name => $"{Origin.Icao} → {Destination.Icao}";

    /// <summary>The whole way: the departure, the navlog's points and the arrival.</summary>
    public IReadOnlyList<RoutePoint> Points => [new(Origin.Lat, Origin.Lon), .. Fixes, new(Destination.Lat, Destination.Lon)];
}
