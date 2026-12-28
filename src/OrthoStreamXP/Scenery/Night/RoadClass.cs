namespace OrthoStreamXP.Scenery;

/// <summary>The kinds of road and railway the night lights tell apart; power lines, unpaved roads and the rest are <see cref="None"/>.</summary>
internal enum RoadClass : byte
{
    None,
    Motorway,
    Ramp,
    Primary,
    Secondary,
    Local,
    Railway,
}

/// <summary>
/// How a class of road is lit: its width, how bright its lamps and street are, how far apart its lamps stand, and
/// whether they stand on both kerbs in turn or all on one; the share of its lamps lit where nothing is built up, and
/// how built up a place is (<see cref="RoadNetwork.BuiltUp"/>) from which all are lit.
/// </summary>
internal readonly record struct RoadLook(double WidthM, double Brightness, double LampSpacingM, bool LinedWithHouses, bool LampsBothSides,
    double CountryLitShare = RoadClasses.CountryLitShare, double FullyLitBuiltUp = RoadClasses.VillageBuiltUp);

/// <summary>
/// X-Plane's road subtypes (the network "road type" of lib/g10/roads.net as a DSF stores it, and of OrthoLife's
/// ortholife/roads_EU.net, which keeps X-Plane's numbers) sorted into <see cref="RoadClass"/>es: 10-29 primary, 30-49
/// secondary, 50-71 local streets (70-71 single-lane roads, and OrthoLife's service roads), 100-119 motorways, 120-129
/// ramps, 151-154 railways (main, branch, other, tram), 220 power lines. 72 is OrthoLife's unpaved road, which has no
/// lamps. A type ending in 9 is the rural variant of its road.
/// </summary>
internal static class RoadClasses
{
    /// <summary>A rural road's lamps: this much as bright, this many times as far apart.</summary>
    public const double RuralBrightness = 0.45, RuralSpacing = 1.8;
    /// <summary>A road's share of lamps lit where nothing is built up; all are lit from <see cref="VillageBuiltUp"/> on.</summary>
    public const double CountryLitShare = 0.2, VillageBuiltUp = 0.25;
    /// <summary>OrthoLife's unpaved road (ortholife/roads_EU.net only): no lamps.</summary>
    private const int Unpaved = 72;

    public static RoadClass Of(int subtype, out bool rural)
    {
        RoadClass road = subtype switch
        {
            >= 10 and < 30 => RoadClass.Primary,
            >= 30 and < 50 => RoadClass.Secondary,
            Unpaved => RoadClass.None,
            >= 50 and < 100 => RoadClass.Local,
            >= 100 and < 120 => RoadClass.Motorway,
            >= 120 and < 130 => RoadClass.Ramp,
            >= 151 and <= 154 => RoadClass.Railway,
            _ => RoadClass.None,
        };
        rural = road is RoadClass.Primary or RoadClass.Secondary or RoadClass.Local && subtype % 10 == 9;
        return road;
    }

    public static RoadLook Look(RoadClass road) => road switch
    {
        RoadClass.Motorway => new RoadLook(16, 1.00, 45, false, true),
        RoadClass.Ramp => new RoadLook(8, 0.90, 35, false, false),
        RoadClass.Primary => new RoadLook(12, 0.95, 35, true, true),
        RoadClass.Secondary => new RoadLook(10, 0.85, 32, true, true),
        RoadClass.Local => new RoadLook(6, 0.60, 28, true, false),
        // A track is dark in the country; through a town its stations, yards and level crossings are lit, more of
        // them the more built up the town is.
        RoadClass.Railway => new RoadLook(8, 0.70, 50, false, true, CountryLitShare: 0, FullyLitBuiltUp: 1),
        _ => new RoadLook(0, 0, double.PositiveInfinity, false, false),
    };

    /// <summary>Whether a road counts towards how built up a place is (town streets, not motorways, country roads or railways).</summary>
    public static bool IsStreet(RoadClass road, bool rural) => !rural && road is RoadClass.Primary or RoadClass.Secondary or RoadClass.Local;
}
