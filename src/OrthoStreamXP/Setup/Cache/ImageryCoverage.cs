using System.Buffers.Binary;
using System.Windows;
using System.Windows.Media;
using OrthoStreamXP.Scenery;
using OrthoStreamXP.Textures;
using SharpCompress.Archives.SevenZip;

namespace OrthoStreamXP.Setup;

/// <summary>Terrain footprints from the active package DSF, in the same normalized map coordinates as source tiles.</summary>
internal static class ImageryCoverage
{
    private const uint Scale16 = 0x5343414C;

    public static Dictionary<TextureName, StreamGeometry> Read(MountSettings settings, AreaName area)
    {
        int south = (int)Math.Floor(area.Lat / 10.0) * 10, west = (int)Math.Floor(area.Lon / 10.0) * 10;
        var folder = new AreaName(south, west);
        foreach (PackagePlan package in settings.Packages)
        {
            string path = Path.Combine(package.Source, "Earth nav data", folder.ToString(), area + ".dsf");
            if (!File.Exists(path)) continue;
            Dictionary<TextureName, StreamGeometry> result = Read(path);
            if (result.Count > 0) return result;
        }
        return new Dictionary<TextureName, StreamGeometry>();
    }

    private static Dictionary<TextureName, StreamGeometry> Read(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (DsfNetworkReader.IsCompressed(bytes))
        {
            using var archive = SevenZipArchive.OpenArchive(path, new SharpCompress.Readers.ReaderOptions());
            using var stream = archive.Entries.First(entry => !entry.IsDirectory).OpenEntryStream();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            bytes = buffer.ToArray();
        }
        var dsf = DsfFile.Parse(bytes);
        if (!dsf.Definitions.TryGetValue(DsfFile.Terrains, out var terrains)) return new Dictionary<TextureName, StreamGeometry>();
        TextureName?[] definitions = terrains.Select<string, TextureName?>(terrain =>
        {
            var name = TerrainDefinitions.TextureOf(Path.GetFileName(terrain), out bool water, out bool sea);
            return water || sea ? null : name is { } texture ? texture with { Code = TextureName.CacheCode } : null;
        }).ToArray();
        byte[][] pools = [.. dsf.Geodesy.Where(atom => atom.Id == DsfFile.Pool16).Select(atom => atom.Body)];
        byte[][] scales = [.. dsf.Geodesy.Where(atom => atom.Id == Scale16).Select(atom => atom.Body)];
        var points = new Dictionary<int, Point[]>();
        var geometries = new Dictionary<TextureName, StreamGeometry>();
        var contexts = new Dictionary<TextureName, StreamGeometryContext>();
        var corners = new List<Point>();
        byte[] commands = dsf.Commands;
        int pool = 0, definition = 0;
        TextureName? active = null;
        try
        {
            for (int at = 0; at < commands.Length;)
            {
                byte command = commands[at++];
                switch (command)
                {
                    case 1: pool = U16(commands, at); at += 2; break;
                    case 2 or 8 or 10: at += 4; break;
                    case 3: definition = commands[at++]; break;
                    case 4: definition = U16(commands, at); at += 2; break;
                    case 5: definition = BinaryPrimitives.ReadInt32LittleEndian(commands.AsSpan(at)); at += 4; break;
                    case 6: at++; break;
                    case 7: at += 2; break;
                    case 9: at += 1 + 2 * commands[at]; break;
                    case 11: at += 1 + 4 * commands[at]; break;
                    case 12: at += 2; at += 1 + 2 * commands[at]; break;
                    case 13: at += 6; break;
                    case 14:
                        at += 2;
                        int windings = commands[at++];
                        for (int i = 0; i < windings; i++) at += 1 + 2 * commands[at];
                        break;
                    case 15: at += 2; at += 1 + 2 * (commands[at] + 1); break;
                    case 16 or 17 or 18:
                        active = definitions[definition];
                        at += command == 16 ? 0 : command == 17 ? 1 : 9;
                        break;
                    case >= 23 and <= 31:
                        int form = (command - 23) % 3;
                        int primitive = (command - 23) / 3;
                        corners.Clear();
                        if (form == 2)
                        {
                            int first = U16(commands, at), last = U16(commands, at + 2);
                            at += 4;
                            if (active.HasValue)
                                for (int i = first; i < last; i++) corners.Add(PointAt(pool, i));
                        }
                        else
                        {
                            int count = commands[at++], stride = form == 0 ? 2 : 4;
                            if (active.HasValue)
                                for (int i = 0; i < count; i++)
                                {
                                    int start = at + i * stride;
                                    corners.Add(PointAt(form == 0 ? pool : U16(commands, start), U16(commands, start + stride - 2)));
                                }
                            at += count * stride;
                        }
                        if (active is { } texture && corners.Count >= 3)
                        {
                            if (!contexts.TryGetValue(texture, out var geometry))
                            {
                                var streamGeometry = new StreamGeometry { FillRule = FillRule.Nonzero };
                                geometries.Add(texture, streamGeometry);
                                contexts.Add(texture, geometry = streamGeometry.Open());
                            }
                            for (int i = 2; i < corners.Count; i += primitive == 0 ? 3 : 1)
                            {
                                Point a = corners[primitive == 2 ? 0 : i - 2], b = corners[i - 1], c = corners[i];
                                if (Vector.CrossProduct(b - a, c - a) < 0) (b, c) = (c, b);
                                geometry.BeginFigure(a, isFilled: true, isClosed: true);
                                geometry.LineTo(b, isStroked: false, isSmoothJoin: false);
                                geometry.LineTo(c, isStroked: false, isSmoothJoin: false);
                            }
                        }
                        break;
                    case 32: at += 1 + commands[at]; break;
                    case 33: at += 2 + U16(commands, at); break;
                    case 34: at = checked(at + 4 + (int)BinaryPrimitives.ReadUInt32LittleEndian(commands.AsSpan(at))); break;
                    default: throw new InvalidDataException($"Unsupported DSF command {command} in {path}.");
                }
            }
        }
        finally { foreach (var context in contexts.Values) context.Close(); }
        foreach (var geometry in geometries.Values) geometry.Freeze();
        return geometries;

        Point PointAt(int index, int point)
        {
            if (!points.TryGetValue(index, out var poolPoints))
                points.Add(index, poolPoints = Decode(pools[index], scales[index]));
            return poolPoints[point];
        }
    }

    private static Point[] Decode(byte[] pool, byte[] scale)
    {
        int count = BinaryPrimitives.ReadInt32LittleEndian(pool), at = 5;
        if (count < 0 || count > ushort.MaxValue + 1 || pool[4] < 2)
            throw new InvalidDataException("Invalid 16-bit terrain point pool.");
        var lon = new ushort[count];
        var lat = new ushort[count];
        DecodePlane(lon);
        DecodePlane(lat);
        double longitudeScale = BinaryPrimitives.ReadSingleLittleEndian(scale), longitudeOffset = BinaryPrimitives.ReadSingleLittleEndian(scale.AsSpan(4));
        double latitudeScale = BinaryPrimitives.ReadSingleLittleEndian(scale.AsSpan(8)), latitudeOffset = BinaryPrimitives.ReadSingleLittleEndian(scale.AsSpan(12));
        var result = new Point[count];
        for (int i = 0; i < count; i++)
        {
            double longitude = longitudeOffset + longitudeScale * lon[i] / 65535;
            double latitude = latitudeOffset + latitudeScale * lat[i] / 65535;
            result[i] = new((longitude + 180) / 360, (1 - Math.Asinh(Math.Tan(latitude * Math.PI / 180)) / Math.PI) / 2);
        }
        return result;

        void DecodePlane(Span<ushort> values)
        {
            byte encoding = pool[at++];
            if (encoding > 3) throw new InvalidDataException($"Unknown terrain pool encoding {encoding}.");
            ushort sum = 0;
            for (int i = 0; i < values.Length;)
            {
                byte code = encoding < 2 ? (byte)1 : pool[at++];
                int run = code & 0x7f;
                if (run == 0 || run > values.Length - i) throw new InvalidDataException("Invalid terrain pool run.");
                bool repeat = (code & 0x80) != 0;
                ushort value = U16(pool, at);
                for (int end = i + run; i < end; i++)
                {
                    if (!repeat) { value = U16(pool, at); at += 2; }
                    values[i] = (encoding & 1) == 0 ? value : sum = unchecked((ushort)(sum + value));
                }
                if (repeat) at += 2;
            }
        }
    }

    private static ushort U16(byte[] bytes, int at) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at));
}
