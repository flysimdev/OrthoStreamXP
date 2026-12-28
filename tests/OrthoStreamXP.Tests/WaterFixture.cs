using OrthoGlobalXP.Scenery;

namespace OrthoStreamXP.Tests;

/// <summary>
/// A made-up X-Plane tile +50+014 and a map of it with one lake of some 40 km², enough for the real sceneryobjects-build.exe and
/// OrthoGlobalXP's engine to correct its water without X-Plane or a download.
/// </summary>
internal static class WaterFixture
{
    /// <summary>The DSF of OrthoGlobalXP's tests (its SyntheticDsf): land all over, a little water, a road.</summary>
    private const string Dsf = """
        WFBMTkVEU0YBAAAAREFFSFMAAABQT1JQSwAAAHNpbS93ZXN0ADE0AHNpbS9lYXN0ADE1AHNpbS9ub3J0aAA1MQBzaW0vc291dGgANTAAc2ltL3BsYW5ldABlYXJ0aABORk
        VElAAAAFRSRVQ2AAAAdGVycmFpbl9XYXRlcgBsaWIvZzEwL3RlcnJhaW4xMC9mYWtlX2xhbmQudGVyAFRKQk8VAAAAbGliL2Zha2Uub2JqAFlMT1AVAAAAbGliL2Zha2Uu
        Zm9yAFdURU4aAAAAbGliL2cxMC9yb2Fkcy5uZXQATk1FRBIAAABlbGV2YXRpb24ARE9FR4YBAABMT09QRAAAAAUAAAAFAQAA//8AAAEAAIABAAAAAP//AAABgAEAAAAAAA
        AAACyBAf9/AAAAAAAAAAAB/38AAAAAAAAAAExPT1A+AAAAAwAAAAcB6APoAwAAAegDAADoAwFkAAAAAAAB/38AAAAAAf9/AAAAAAEAAAAA//8BAAD//wEATE9PUBsAAAAD
        AAAAAgEwdegDAAABMHUAAOgDTEFDUzAAAAAAAIA/AABgQQAAgD8AAEhCAP9/RwAAAMcAAABAAACAvwAAAEAAAIC/TEFDU0AAAAAAAIA/AABgQQAAgD8AAEhCAAB6RAAAAA
        AAAABAAACAvwAAAEAAAIC/AACAPwAAAAAAAIA/AAAAAExBQ1MYAAAAAACAPwAAYEEAAIA/AABIQjIzT1AxAAAAAgAAAAQAAAAAQAAAAIAAAAAAQAAAAEAAAAAAAAAAAAAA
        AAAAAAAAAAAyM0NTKAAAAAAAgD8AAGBBAACAPwAASEIAAIA/AAAAAAAAgD8AAAAAU01FRDQAAABJTUVEHAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAARE1FRBAAAAABAgMEBQ
        YHCFNETUNtAAAAAwEBAAASAQAAAAAAAIC/HQYEAAAAAQACAAMAAAASAgAAAAAAQBxHFwMAAAEABAADAAEBABIBAAAAAAAAgL8XAwAAAQACAAECAAMABwAADAAAAwAAAQAC
        AAEAAAMABgEJAgAAAQD0qc8DHBy75SF7eAc90tRy
        """;

    /// <summary>A map in Geofabrik's format (.osm.pbf): one way, natural=water and water=lake.</summary>
    private const string Map = """
        AAAADQoJT1NNSGVhZGVyGAIKAAAAAAsKB09TTURhdGEYcwpxChgKAAoHbmF0dXJhbAoFd2F0ZXIKBGxha2USQAoOCAJAwN+03wNIwILzhwEKDggEQMDftN8DSMCL7YgBCg
        4IBkCA5PHfA0jAi+2IAQoOCAhAgOTx3wNIwILzhwESExoRCAESAgECGgICA0IFAgICAgU=
        """;

    private const string Index = """
        {"features":[{"properties":{"id":"testland","parent":"europe","urls":{"pbf":"https://example.org/testland-latest.osm.pbf"}},
          "geometry":{"type":"Polygon","coordinates":[[[13,49],[16,49],[16,52],[13,52],[13,49]]]}}]}
        """;

    public static void WriteTile(TempTree tree, string xplane) =>
        tree.WriteBytes(Path.GetRelativePath(tree.Root, Path.Join(GlobalScenery.EarthNavDataOf(xplane), "+50+010", "+50+014.dsf")), Convert.FromBase64String(Dsf));

    /// <summary>Puts the map where the worker keeps its downloads, so it has nothing to download.</summary>
    public static void WriteMap(TempTree tree, string downloads)
    {
        tree.WriteText(Path.Join(downloads, "index-v1.json"), Index);
        tree.WriteBytes(Path.Join(downloads, "testland-latest.osm.pbf"), Convert.FromBase64String(Map));
    }
}
