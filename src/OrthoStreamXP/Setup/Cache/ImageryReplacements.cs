using System.Text.Json;
using System.Text.Json.Serialization;
using OrthoStreamXP.Textures;

namespace OrthoStreamXP.Setup;

internal sealed record ImageryChoice(string Source, int? WaybackRelease, double TransitionFraction,
    double BrightnessStrength = 1, double ContrastStrength = 1, bool Exclusive = false, Guid? Revision = null,
    int? MaximumSize = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ImageryColour? Colour = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool BlendOutside = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool DisableAutomaticColourCorrection = false);

internal readonly record struct OutsideTransition(TextureName Origin, ImageryChoice Choice,
    double Left, double Top, double Side)
{
    public const double MaximumWidth = 0.25;
}

internal enum ImageSide { North, East, South, West }
internal readonly record struct TransitionEdge(ImageSide Side, double Start, double End);

/// <summary>Replacement choices belong to a cache location and survive clearing its files.</summary>
internal sealed class ImageryReplacements
{
    private readonly Dictionary<string, ImageryChoice> _choices;
    private readonly string _path;
    private readonly Dictionary<TextureName, TextureName> _references = [];
    private readonly Dictionary<AreaName, TextureName?> _areaReferences = [];
    private int[] _outsideZooms;
    private int[] _replacementZooms;

    private ImageryReplacements(string path, Dictionary<string, ImageryChoice> choices)
    {
        _path = path;
        _choices = choices;
        _outsideZooms = OutsideZooms(choices);
        _replacementZooms = ReplacementZooms(choices);
    }

    private static int[] OutsideZooms(Dictionary<string, ImageryChoice> choices) =>
        [.. choices.Where(pair => pair.Value.BlendOutside)
            .Select(pair => int.TryParse(pair.Key.AsSpan(0, pair.Key.IndexOf('/')), out int zoom) ? zoom : 0)
            .Where(zoom => zoom is >= 4 and <= 22).Distinct().Order()];

    private static int[] ReplacementZooms(Dictionary<string, ImageryChoice> choices) =>
        [.. choices.Keys.Select(key => key.Split('/'))
            .Where(parts => parts.Length == 3)
            .Select(parts => int.TryParse(parts[0], out int zoom) ? zoom : 0)
            .Where(zoom => zoom is >= 4 and <= 22).Distinct().Order()];

    public TransitionEdge[] ExposedEdges(TextureName texture, ImageryChoice choice)
    {
        int step = Tiles.TextureSpan;
        var zooms = _replacementZooms.Append(texture.Zoom).Distinct().ToArray();
        var exposed = new List<TransitionEdge>();
        foreach (var side in Enum.GetValues<ImageSide>())
        {
            bool horizontal = side is ImageSide.North or ImageSide.South;
            bool before = side is ImageSide.North or ImageSide.West;
            int along = horizontal ? texture.Col : texture.Row;
            int cross = (horizontal ? texture.Row : texture.Col) + (before ? 0 : step);
            var covered = new List<(double Start, double End)>();
            foreach (int zoom in zooms)
            {
                double scale = Math.ScaleB(1, zoom - texture.Zoom);
                int world = 1 << zoom;
                int crossTile = (int)Math.Floor((cross * scale - (before ? 0.000001 : 0)) / step) * step;
                if (horizontal && (crossTile < 0 || crossTile >= world)) continue;
                double first = along * scale, length = step * scale;
                for (int tile = (int)Math.Floor(first / step) * step; tile < first + length; tile += step)
                {
                    int row = horizontal ? crossTile : tile;
                    int col = ((horizontal ? tile : crossTile) + world) % world;
                    var neighbor = new TextureName(row, col, TextureName.CacheCode, zoom);
                    if (SameSource(ChoiceFor(neighbor), choice))
                        covered.Add((Math.Max(0, (tile - first) / length), Math.Min(1, (tile + step - first) / length)));
                }
            }
            double coveredUntil = 0;
            foreach (var interval in covered.OrderBy(interval => interval.Start))
            {
                if (interval.Start > coveredUntil) exposed.Add(new(side, coveredUntil, interval.Start));
                coveredUntil = Math.Max(coveredUntil, interval.End);
            }
            if (coveredUntil < 1) exposed.Add(new(side, coveredUntil, 1));
        }
        return [.. exposed];
    }

    public OutsideTransition[] OutsideFor(TextureName texture, bool preview = false)
    {
        if (_outsideZooms.Length == 0 || ChoiceFor(texture) is { BlendOutside: true } or { Exclusive: true })
            return [];
        int step = Tiles.TextureSpan;
        var result = new List<OutsideTransition>();
        foreach (int zoom in _outsideZooms)
        {
            double scale = Math.ScaleB(1, zoom - texture.Zoom);
            double x = texture.Col * scale / step, y = texture.Row * scale / step;
            int columns = (1 << zoom) / step;
            double padding = OutsideTransition.MaximumWidth;
            for (int row = Math.Max(0, (int)Math.Ceiling(y - 1 - padding)); row <= Math.Min(columns - 1, (int)Math.Floor(y + scale + padding)); row++)
            for (int col = (int)Math.Ceiling(x - 1 - padding); col <= (int)Math.Floor(x + scale + padding); col++)
            {
                var origin = new TextureName(row * step, (col + columns) % columns * step, TextureName.CacheCode, zoom);
                if (!_choices.TryGetValue(Key(origin), out var choice) || !choice.BlendOutside || choice.Exclusive
                    || choice.Source == "auto") continue;
                double left = (col - x) / scale, top = (row - y) / scale, side = 1 / scale;
                if (left <= 0 && top <= 0 && left + side >= 1 && top + side >= 1) continue;
                double dx = Math.Max(0, Math.Max(left - 1, -left - side));
                double dy = Math.Max(0, Math.Max(top - 1, -top - side));
                double width = side * (preview ? padding : choice.TransitionFraction);
                if (dx * dx + dy * dy >= width * width) continue;
                result.Add(new(origin, choice, left, top, side));
            }
        }
        return [.. result];
    }

    public static ImageryReplacements Load(string cache)
    {
        string normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cache)).ToUpperInvariant();
        string id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(normalized)));
        string path = Path.Join(AppPaths.Root, "imagery-replacements", id + ".json");
        Dictionary<string, ImageryChoice> choices = File.Exists(path)
            ? JsonSerializer.Deserialize<Dictionary<string, ImageryChoice>>(File.ReadAllBytes(path))
                ?? throw new InvalidDataException("Invalid imagery replacement file.")
            : [];
        // Earlier versions stored a size limit when only a coarse mip was cached.
        // Keep the selected source and blend for the full texture. Cloud donors have their own scope.
        foreach (var (key, choice) in choices.Where(entry => entry.Value.MaximumSize is not null
            && !entry.Key.StartsWith("repair/", StringComparison.Ordinal)).ToArray())
            choices[key] = choice with { MaximumSize = null };
        return new(path, choices);
    }

    public ImageryChoice? ChoiceFor(TextureName texture)
    {
        if (_choices.TryGetValue(Key(texture), out ImageryChoice? choice)) return choice;
        ImageryChoice? area = _choices.GetValueOrDefault(AreaKey(AreaName.Of(texture)));
        if (texture.Zoom != 18 || area is { Source: not "auto" }) return area;
        return _choices.GetValueOrDefault(Key(AreaTexture(texture))) ?? area;
    }

    private static bool Fits(ImageryChoice choice, int size) => choice.MaximumSize is null || size <= choice.MaximumSize;

    private static TextureName AreaTexture(TextureName texture)
    {
        int step = Tiles.TextureSpan;
        return new(texture.Row / (step * 4) * step, texture.Col / (step * 4) * step, TextureName.CacheCode, 16);
    }

    public bool HasSavedRules => File.Exists(_path);
    public bool CloudRepairDeleted(TextureName texture) => _choices.ContainsKey("no-repair/" + Key(texture));

    public void RemoveCloudCorrection(IReadOnlySet<TextureName> textures)
    {
        var updated = new Dictionary<string, ImageryChoice>(_choices);
        foreach (TextureName texture in textures)
        {
            updated.Remove("repair/" + Key(texture));
            updated["no-repair/" + Key(texture)] = new("auto", null, 0);
        }
        Write(updated);

        string folder = Path.ChangeExtension(_path, ".repairs");
        if (!Directory.Exists(folder)) return;
        foreach (TextureName texture in textures)
        {
            string prefix = FormattableString.Invariant($"{texture.Zoom}-{texture.Row}-{texture.Col}-");
            foreach (string file in Directory.EnumerateFiles(folder, prefix + "*"))
                if (Path.GetExtension(file) is ".json" or ".review") File.Delete(file);
        }
    }
    public ImageryChoice? CloudDonorFor(TextureName texture, int size) =>
        _choices.GetValueOrDefault("repair/" + Key(texture)) is { } choice && Fits(choice, size)
            && !SameImagery(ChoiceFor(texture), choice) ? choice : null;

    public void SaveCloudDonor(IEnumerable<TextureName> textures, ImageryChoice? donor)
        => Write(WithCloudDonor(textures, donor)._choices);

    public ImageryReplacements WithCloudDonor(IEnumerable<TextureName> textures, ImageryChoice? donor)
    {
        var updated = new Dictionary<string, ImageryChoice>(_choices);
        foreach (TextureName texture in textures)
        {
            string key = "repair/" + Key(texture);
            if (donor is null) updated.Remove(key);
            else
            {
                updated[key] = donor;
                updated.Remove("no-repair/" + Key(texture));
            }
        }
        return new ImageryReplacements(_path, updated);
    }

    public string RepairRecipePath(TextureName texture, int zoom, int size) =>
        Path.Combine(Path.ChangeExtension(_path, ".repairs"), FormattableString.Invariant($"{texture.Zoom}-{texture.Row}-{texture.Col}-{zoom}-{size}.json"));

    public IEnumerable<string> NearbyRepairRecipes(TextureName texture)
    {
        string folder = Path.ChangeExtension(_path, ".repairs");
        if (!Directory.Exists(folder)) yield break;
        int step = Tiles.TextureSpan, world = 1 << texture.Zoom;
        var locations = new List<TextureName> { texture,
            texture with { Row = texture.Row - step }, texture with { Row = texture.Row + step },
            texture with { Col = (texture.Col - step + world) % world }, texture with { Col = (texture.Col + step) % world } };
        if (texture.Zoom == 18) locations.Add(AreaTexture(texture));
        if (texture.Zoom == 16)
            for (int y = 0; y < 4; y++)
            for (int x = 0; x < 4; x++)
                locations.Add(new(texture.Row * 4 + y * step, texture.Col * 4 + x * step, texture.Code, 18));
        foreach (TextureName location in locations)
            foreach (string file in Directory.EnumerateFiles(folder, FormattableString.Invariant($"{location.Zoom}-{location.Row}-{location.Col}-*.json")))
                yield return file;
    }

    public static bool SameSource(ImageryChoice? left, ImageryChoice right) =>
        left is not null && SameImagery(left, right) && left.Exclusive == right.Exclusive;

    public static bool SameImagery(ImageryChoice? left, ImageryChoice right) =>
        left is not null && left.Source == right.Source && left.WaybackRelease == right.WaybackRelease;

    public TextureName ReferenceFor(TextureName texture, ImageryChoice choice)
    {
        if (texture.Zoom == 18 && SameSource(ChoiceFor(AreaTexture(texture)), choice))
            texture = AreaTexture(texture);
        texture = texture with { Code = TextureName.CacheCode };
        lock (_references)
        {
            if (_references.TryGetValue(texture, out TextureName known)) return known;
            var group = new HashSet<TextureName> { texture };
            var boundary = new HashSet<TextureName>();
            var pending = new Queue<TextureName>();
            pending.Enqueue(texture);
            int step = Tiles.TextureSpan, world = 1 << texture.Zoom;
            while (pending.TryDequeue(out TextureName current))
            {
                Add(current with { Row = current.Row - step });
                Add(current with { Row = current.Row + step });
                Add(current with { Col = (current.Col - step + world) % world });
                Add(current with { Col = (current.Col + step) % world });
            }
            double row = group.Average(tile => tile.Row), col = group.Average(tile => tile.Col);
            var samples = boundary.Count == 0 ? group : boundary;
            TextureName reference = samples.OrderBy(tile => Math.Abs(tile.Row - row) + Math.Abs(tile.Col - col))
                .ThenBy(tile => tile.Row).ThenBy(tile => tile.Col).First();
            foreach (TextureName tile in group) _references[tile] = reference;
            return reference;

            void Add(TextureName tile)
            {
                if (tile.Row < 0 || tile.Row >= world) return;
                if (SameSource(ChoiceFor(tile), choice))
                {
                    if (group.Add(tile)) pending.Enqueue(tile);
                }
                else boundary.Add(tile);
            }
        }
    }

    public TextureName? SurroundingReferenceFor(TextureName texture, ImageryChoice choice)
    {
        AreaName start = AreaName.Of(texture);
        lock (_areaReferences)
        {
            if (_areaReferences.TryGetValue(start, out var saved)) return saved;
            var group = new HashSet<AreaName> { start };
            var boundary = new HashSet<TextureName>();
            var pending = new Queue<AreaName>();
            pending.Enqueue(start);
            while (pending.TryDequeue(out AreaName area))
            {
                Add(area, -1, 0);
                Add(area, 1, 0);
                Add(area, 0, -1);
                Add(area, 0, 1);
            }

            var center = group.OrderBy(area => area.Lat).ThenBy(area => area.Lon).First();
            TextureName? reference = boundary.OrderBy(sample =>
                {
                    var (lat, lon) = sample.Center;
                    double lonDistance = Math.Abs(lon - center.Lon - 0.5);
                    return Math.Abs(lat - center.Lat - 0.5) + Math.Min(lonDistance, 360 - lonDistance);
                })
                .ThenBy(sample => sample.Row).ThenBy(sample => sample.Col)
                .Select(sample => (TextureName?)sample).FirstOrDefault();
            foreach (var area in group) _areaReferences[area] = reference;
            return reference;

            void Add(AreaName area, int latStep, int lonStep)
            {
                var next = new AreaName(area.Lat + latStep, (area.Lon + lonStep + 540) % 360 - 180);
                if (next.Lat is < -85 or >= 85) return;
                if (SameSource(_choices.GetValueOrDefault(AreaKey(next)), choice))
                {
                    if (group.Add(next)) pending.Enqueue(next);
                    return;
                }

                var sample = TextureName.At(next.Lat + 0.5 - latStep * 0.4,
                    next.Lon + 0.5 - lonStep * 0.4, TextureName.CacheCode, 16);
                if (AreaName.Of(sample) == next) boundary.Add(sample);
            }
        }
    }

    public string? SignatureFor(TextureName texture, string baselineProviders)
    {
        string? direct = DirectSignature(texture, baselineProviders);
        var outside = OutsideFor(texture);
        if (outside.Length == 0) return direct;
        return JsonSerializer.Serialize(new
        {
            Version = 12,
            Direct = direct,
            BaselineProviders = baselineProviders,
            Outside = outside.Select(band => new { Origin = Key(band.Origin), band.Choice,
                Reference = Key(ReferenceFor(band.Origin, band.Choice)) }),
        });
    }

    private string? DirectSignature(TextureName texture, string baselineProviders)
    {
        if (ChoiceFor(texture) is not { } choice) return null;
        if (choice.Exclusive)
        {
            var reference = SurroundingReferenceFor(texture, choice);
            var neighbor = reference is { } sample ? ChoiceFor(sample) : null;
            return JsonSerializer.Serialize(new
            {
                Version = 12,
                BaselineProviders = baselineProviders,
                Choice = choice,
                Reference = reference is { } name ? Key(name) : null,
                ReferenceProvider = neighbor?.Source,
                ReferenceRelease = neighbor?.WaybackRelease,
            });
        }
        var perimeter = ReferenceFor(texture, choice);
        var surrounding = ChoiceFor(perimeter);
        return JsonSerializer.Serialize(new
        {
            Version = 12,
            BaselineProviders = baselineProviders,
            Choice = choice,
            Reference = Key(perimeter),
            ReferenceProvider = surrounding?.Source,
            ReferenceRelease = surrounding?.WaybackRelease,
            Edges = ExposedEdges(texture, choice),
        });
    }

    public void Save(IEnumerable<TextureName> textures, ImageryChoice? choice, IReadOnlySet<AreaName>? wholeAreas = null)
        => Write(WithChoice(textures, choice, wholeAreas)._choices);

    public void Save(ImageryReplacements updated)
    {
        if (!ReferenceEquals(this, updated)) Write(updated._choices);
    }

    public ImageryReplacements WithChoice(IEnumerable<TextureName> textures, ImageryChoice? choice, IReadOnlySet<AreaName>? wholeAreas = null)
    {
        if (choice?.MaximumSize is not null) choice = choice with { MaximumSize = null };
        var updated = new Dictionary<string, ImageryChoice>(_choices);
        if (wholeAreas is not null)
        {
            foreach (AreaName area in wholeAreas)
            {
                string key = AreaKey(area);
                if (choice is null) updated.Remove(key);
                else updated[key] = choice with { Exclusive = choice.Source != "auto", BlendOutside = false };
            }
            foreach (string key in updated.Keys.ToArray())
            {
                string[] parts = key.Split('/');
                if (parts.Length == 3 && int.TryParse(parts[0], out int zoom) && int.TryParse(parts[1], out int row)
                    && int.TryParse(parts[2], out int col) && TextureName.TryCreate(row, col, TextureName.CacheCode, zoom, out var texture)
                    && wholeAreas.Contains(AreaName.Of(texture))) updated.Remove(key);
            }
        }
        foreach (TextureName texture in textures)
        {
            if (wholeAreas?.Contains(AreaName.Of(texture)) == true) continue;
            string key = Key(texture);
            if (choice is null)
            {
                updated.Remove(key);
                var remaining = new ImageryReplacements(_path, updated);
                if (remaining.ChoiceFor(texture) is { Source: not "auto" })
                    updated[key] = new ImageryChoice("auto", null, 0, Revision: Guid.NewGuid());
            }
            else updated[key] = choice;
        }

        return new ImageryReplacements(_path, updated);
    }

    private void Write(Dictionary<string, ImageryChoice> updated)
    {
        AtomicFile.Write(_path, JsonSerializer.SerializeToUtf8Bytes(updated));
        _choices.Clear();
        _references.Clear();
        _areaReferences.Clear();
        foreach (var (key, savedChoice) in updated) _choices.Add(key, savedChoice);
        _outsideZooms = OutsideZooms(updated);
        _replacementZooms = ReplacementZooms(updated);
    }

    private static string Key(TextureName texture) =>
        FormattableString.Invariant($"{texture.Zoom}/{texture.Row}/{texture.Col}");

    private static string AreaKey(AreaName area) => "area/" + area;
}
