using System.Text.Json;
using OrthoStreamXP.Scenery;
using OrthoStreamXP.Textures;

namespace OrthoStreamXP.Setup;

[Flags]
internal enum ImageryEdits { None = 0, Replacement = 1, Cloud = 2, Manual = 4 }

internal sealed record CachedImageryTexture(string Path, TextureName Name, TexturePlan Plan, int FirstMip)
{
    public ImageryEdits Edits { get; init; }
    public long Stamp { get; } = File.GetLastWriteTimeUtc(Path).Ticks;
    public DdsLayout Layout => DdsLayout.For(Plan.SizeFor(Name.Zoom));
    public int Size => Layout.SizeOf(FirstMip);
    public int SourceZoom => new StreamedTexture(VirtualPath.Of("textures", Name.Stem + ".dds"), Name, Plan,
        TileStore.DefaultMaxZoom).ZoomFor(FirstMip);

    public byte[] ReadRgb(int minimumMip = 0)
    {
        DdsLayout layout = Layout;
        int mip = Math.Clamp(minimumMip, FirstMip, layout.Levels - 1);
        using var file = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        file.Position = layout.Offset(mip) - (FirstMip == 0 ? 0 : layout.Offset(FirstMip));
        byte[] blocks = new byte[layout.LengthOf(mip)];
        file.ReadExactly(blocks);
        return Dds.DecodeLevel(blocks, layout.SizeOf(mip), layout.SizeOf(mip));
    }

    public bool MayContainCloud(TextureBuilder builder)
    {
        int mip = Math.Clamp((int)Math.Log2(Layout.Size / (double)CloudRepair.SampleSize), FirstMip, Layout.Levels - 1);
        byte[] rgb = builder.ResizeTo(ReadRgb(mip), Layout.SizeOf(mip), CloudRepair.SampleSize);
        // DDS compression can drop a few marginal pixels below the full detector's thresholds.
        return CloudRepair.MayContainCloud(rgb, 16) || CloudRepair.MayContainHaze(rgb, 600);
    }

    public static CachedImageryTexture[] Scan(MountSettings settings)
    {
        string prefix = System.IO.Path.TrimEndingDirectorySeparator(settings.PlanCache) + System.IO.Path.DirectorySeparatorChar;
        var rules = ImageryReplacements.Load(settings.Cache);
        var manual = settings.ManualImagery;
        bool hasManual = manual.HasApplied;
        string recipeFolder = System.IO.Path.GetDirectoryName(rules.RepairRecipePath(default, 0, 0))!;
        var history = Directory.Exists(recipeFolder)
            ? new DirectoryInfo(recipeFolder).EnumerateFiles("*.json").ToLookup(file => file.Name.Split('.')[0], StringComparer.Ordinal)
            : Enumerable.Empty<FileInfo>().ToLookup(file => file.Name, StringComparer.Ordinal);
        return [.. CacheAreas.ReplaceableTextures(settings.Cache, settings.ImageryCacheKey)
            .Where(item => item.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .GroupBy(item => item.Name with { Code = TextureName.CacheCode })
            .Select(group => group.MinBy(item => item.Mip))
            .Select(item => new CachedImageryTexture(item.Path, item.Name with { Code = TextureName.CacheCode }, item.Plan, Math.Max(0, item.Mip)))
            .Select(texture => texture with { Edits = ReadEdits(texture) })
            .OrderBy(item => item.Name.Zoom)];

        ImageryEdits ReadEdits(CachedImageryTexture texture)
        {
            string marker = texture.Path + ".imagery";
            bool replaced = rules.ChoiceFor(texture.Name, texture.Size) is { Source: not "auto" };
            if ((replaced || hasManual) && File.Exists(marker))
            {
                try
                {
                    string signature = File.ReadAllText(marker);
                    if (signature.StartsWith(FormattableString.Invariant($"{texture.Stamp}:"), StringComparison.Ordinal))
                    {
                        if (hasManual && signature.Contains("\nmanual:", StringComparison.Ordinal)
                            && manual.Find(texture.Name, texture.Size) is not null) return ImageryEdits.Manual;
                    }
                    else replaced = false;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { replaced = false; }
            }
            else replaced = false;

            if (rules.CloudRepairDeleted(texture.Name)) return replaced ? ImageryEdits.Replacement : ImageryEdits.None;
            string recipe = rules.RepairRecipePath(texture.Name, texture.SourceZoom, texture.Size);
            int? patches = TextureBuilder.ReviewedPatches(System.IO.Path.ChangeExtension(recipe, "review"), texture.Stamp);
            bool repaired = patches.HasValue ? patches.Value > 0 : LegacyRepair(texture, System.IO.Path.GetFileNameWithoutExtension(recipe));
            return (replaced ? ImageryEdits.Replacement : ImageryEdits.None) | (repaired ? ImageryEdits.Cloud : ImageryEdits.None);
        }

        bool LegacyRepair(CachedImageryTexture texture, string key)
        {
            foreach (var file in history[key])
            {
                // Older builds saved the recipe just before writing the texture but did not record its patch count.
                long age = texture.Stamp - file.LastWriteTimeUtc.Ticks;
                if (age < 0 || age > TimeSpan.TicksPerMinute) continue;
                if (file.Name.EndsWith(".selected.json", StringComparison.Ordinal)
                    && rules.CloudDonorFor(texture.Name, texture.Size) is null) continue;
                try
                {
                    using var stream = file.OpenRead();
                    using var document = JsonDocument.Parse(stream);
                    if (document.RootElement.TryGetProperty("Patches", out var patches) && patches.GetArrayLength() > 0) return true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
            }
            return false;
        }
    }
}
