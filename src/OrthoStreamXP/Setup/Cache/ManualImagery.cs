using OrthoStreamXP.Textures;
using SkiaSharp;

namespace OrthoStreamXP.Setup;

internal sealed class ManualImagery(string folder)
{
    public string Folder { get; } = folder;
    public string SamplesFolder => Path.Combine(Folder, "Samples");
    public bool HasApplied => Directory.Exists(Path.Combine(Folder, "Applied"));

    private static string Prefix(TextureName name) => FormattableString.Invariant($"{name.Zoom}-{name.Row}-{name.Col}-");

    private string Applied(TextureName name, int size) =>
        Path.Combine(Folder, "Applied", $"{Prefix(name)}{size}.png");

    private string Editable(TextureName name, int size) =>
        Path.Combine(Folder, $"{Prefix(name)}{size}.png");

    public string? Find(TextureName name, int size)
    {
        if (!HasApplied) return null;
        for (int available = Math.Max(1, size); available <= TextureSizing.MaxSize; available *= 2)
        {
            string path = Applied(name, available);
            if (File.Exists(path)) return path;
        }
        return null;
    }

    public bool Has(TextureName name) => Find(name, 1) is not null;
    public bool HasEditable(TextureName name) => CorrectionFiles(Folder, name).Any();

    public string Export(TextureName name, int size, byte[] rgb) => ExportPng(Editable(name, size), size, rgb);

    public string ExportSample(CachedImageryTexture texture)
    {
        string file = FormattableString.Invariant($"{texture.Name.Stem}-ZL{texture.SourceZoom}-{texture.Size}px-{texture.Stamp}.png");
        return ExportPng(Path.Combine(SamplesFolder, file), texture.Size, texture.ReadRgb());
    }

    private static string ExportPng(string path, int size, byte[] rgb)
    {
        if (File.Exists(path)) return path;
        using var bitmap = new SKBitmap(size, size, SKColorType.Rgba8888, SKAlphaType.Opaque);
        Span<byte> pixels = bitmap.GetPixelSpan();
        for (int i = 0, j = 0; i < rgb.Length; i += 3, j += 4)
        {
            rgb.AsSpan(i, 3).CopyTo(pixels[j..]);
            pixels[j + 3] = 255;
        }
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        AtomicFile.Write(path, png.AsSpan());
        return path;
    }

    public void Apply(TextureName name, int size)
    {
        byte[] png = File.ReadAllBytes(Editable(name, size));
        if (Images.HasTransparentPixels(png)) throw new InvalidDataException("Save the edited image without transparency.");
        var image = Images.Decode(png);
        if (image.Width != size || image.Height != size)
            throw new InvalidDataException($"Keep the edited image at {size} × {size} pixels.");
        AtomicFile.Write(Applied(name, size), png);
    }

    public void Remove(TextureName name, bool deleteEditable = false)
    {
        if (deleteEditable)
            foreach (string file in CorrectionFiles(Folder, name)) File.Delete(file);
        foreach (string file in CorrectionFiles(Path.Combine(Folder, "Applied"), name)) File.Delete(file);
    }

    private static IEnumerable<string> CorrectionFiles(string folder, TextureName name)
    {
        if (!Directory.Exists(folder)) yield break;
        string prefix = Prefix(name);
        foreach (string file in Directory.EnumerateFiles(folder, prefix + "*.png", SearchOption.TopDirectoryOnly))
        {
            string stem = Path.GetFileNameWithoutExtension(file);
            if (stem.StartsWith(prefix, StringComparison.Ordinal)
                && int.TryParse(stem.AsSpan(prefix.Length), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out int size)
                && size is >= 1 and <= TextureSizing.MaxSize && (size & (size - 1)) == 0)
                yield return file;
        }
    }
}
