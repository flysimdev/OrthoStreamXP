using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Textures;

internal readonly record struct ImageryColour(double Lightness, double Saturation, double Temperature, double Tint)
{
    public static ImageryColour Neutral => new(0, 1, 0, 0);
}

internal sealed record ImageryPreviewResult(TextureName Name, PreparedImageryPreview? Image, string? Error = null);

internal readonly record struct ImageryMatch((double Source, double Target, double Gain) Tone,
    double Red, double Green, double Blue)
{
    public static ImageryMatch Neutral => new((0, 0, 1), 0, 0, 0);

    public void Apply(Span<byte> pixels, double brightness, double contrast)
    {
        ImageryReplacement.ApplyTone(pixels, Tone, brightness, contrast);
        if (Red == 0 && Green == 0 && Blue == 0) return;
        Span<byte> red = stackalloc byte[256], green = stackalloc byte[256], blue = stackalloc byte[256];
        for (int i = 0; i < 256; i++)
        {
            red[i] = Channel(i + Red);
            green[i] = Channel(i + Green);
            blue[i] = Channel(i + Blue);
        }
        for (int i = 0; i < pixels.Length; i += 3)
        {
            pixels[i] = red[pixels[i]];
            pixels[i + 1] = green[pixels[i + 1]];
            pixels[i + 2] = blue[pixels[i + 2]];
        }

        static byte Channel(double value) => (byte)Math.Clamp(Math.Round(value), 0, 255);
    }
}

internal sealed record PreparedImageryReplacement(byte[] Source, int Size, byte[]? Ordinary,
    byte[]? Protection, ImageryMatch Match,
    TransitionEdge[] Edges)
{
    public byte[] Render(ImageryChoice choice, bool copy = true)
    {
        byte[] image = copy ? (byte[])Source.Clone() : Source;
        if (!choice.DisableAutomaticColourCorrection)
            Match.Apply(image, choice.BrightnessStrength, choice.ContrastStrength);
        ImageryReplacement.ApplyColour(image, choice.Colour);
        if (Ordinary is not null)
            ImageryReplacement.BlendEdges(image, Ordinary, Size, choice.TransitionFraction, Edges, Protection,
                matchEdgeColour: !choice.DisableAutomaticColourCorrection);
        return image;
    }
}

internal sealed record PreparedOutsideTransition(PreparedImageryReplacement Image, OutsideTransition[] Bands,
    ImageryChoice Choice, bool Editing)
{
    public void Render(byte[] picture, int size, ImageryChoice? editedChoice = null, bool copyDonor = true)
    {
        var choice = Editing && editedChoice is not null ? editedChoice : Choice;
        if (choice.TransitionFraction <= 0) return;
        var weights = new byte[size * size];
        foreach (var band in Bands)
        {
            double left = band.Left * size, top = band.Top * size;
            double side = band.Side * size, right = left + side, bottom = top + side;
            double width = side * choice.TransitionFraction;
            int firstX = Math.Max(0, (int)Math.Floor(left - width));
            int lastX = Math.Min(size, (int)Math.Ceiling(right + width));
            int firstY = Math.Max(0, (int)Math.Floor(top - width));
            int lastY = Math.Min(size, (int)Math.Ceiling(bottom + width));
            for (int y = firstY; y < lastY; y++)
            for (int x = firstX; x < lastX; x++)
            {
                double dx = Math.Max(left - x - 0.5, x + 0.5 - right);
                double dy = Math.Max(top - y - 0.5, y + 0.5 - bottom);
                if (dx <= 0 && dy <= 0) continue;
                dx = Math.Max(0, dx);
                dy = Math.Max(0, dy);
                double t = 1 - Math.Sqrt(dx * dx + dy * dy) / width;
                if (t <= 0) continue;
                int pixel = y * size + x;
                weights[pixel] = Math.Max(weights[pixel], (byte)Math.Round(255 * t * t * (3 - 2 * t)));
            }
        }
        byte[] donor = Image.Render(choice with { TransitionFraction = 0 }, copy: copyDonor);
        for (int pixel = 0; pixel < weights.Length; pixel++)
        {
            int weight = weights[pixel];
            if (weight == 0) continue;
            for (int i = pixel * 3; i < pixel * 3 + 3; i++)
                picture[i] = (byte)((donor[i] * weight + picture[i] * (255 - weight) + 127) / 255);
        }
    }
}

internal sealed record PreparedImageryPreview(PreparedImageryReplacement Picture, PreparedOutsideTransition[] Outside,
    bool EditingPicture)
{
    public int Size => Picture.Size;

    public byte[] Render(ImageryChoice choice)
    {
        byte[] image = EditingPicture
            ? Picture.Render(choice)
            : (byte[])Picture.Source.Clone();
        foreach (var transition in Outside) transition.Render(image, Size, choice);
        return image;
    }
}

/// <summary>Feathers a replacement against ordinary imagery only on exposed edges of its selection.</summary>
internal static class ImageryReplacement
{
    public static ImageryMatch MeasureMatch(ReadOnlySpan<byte> replacement, ReadOnlySpan<byte> ordinary)
    {
        var tone = MeasureTone(replacement, ordinary);
        const int range = 510;
        Span<int> red = stackalloc int[2 * range + 1], blue = stackalloc int[2 * range + 1];
        red.Clear();
        blue.Clear();
        int samples = 0;
        for (int i = 0; i < replacement.Length; i += 12)
        {
            int source = Luma(replacement[i], replacement[i + 1], replacement[i + 2]);
            int target = Luma(ordinary[i], ordinary[i + 1], ordinary[i + 2]);
            if (Math.Min(source, target) < 28 || Math.Max(source, target) > 210 ||
                Math.Abs((source - tone.Source) * tone.Gain + tone.Target - target) > 32) continue;
            red[range + (ordinary[i] - ordinary[i + 1]) - (replacement[i] - replacement[i + 1])]++;
            blue[range + (ordinary[i + 2] - ordinary[i + 1]) - (replacement[i + 2] - replacement[i + 1])]++;
            samples++;
        }
        if (samples < 32) return new(tone, 0, 0, 0);

        double redShift = Math.Clamp(Percentile(red, samples, .5) - range, -24, 24);
        double blueShift = Math.Clamp(Percentile(blue, samples, .5) - range, -24, 24);
        // Keep the chromatic shift independent from the brightness and contrast controls.
        double lumaShift = (54 * redShift + 19 * blueShift) / 256;
        return new(tone, redShift - lumaShift, -lumaShift, blueShift - lumaShift);
    }

    public static (double Source, double Target, double Gain) MeasureTone(ReadOnlySpan<byte> replacement, ReadOnlySpan<byte> ordinary)
    {
        Span<int> sourceHistogram = stackalloc int[256];
        Span<int> targetHistogram = stackalloc int[256];
        sourceHistogram.Clear();
        targetHistogram.Clear();
        int samples = 0;
        for (int i = 0; i < replacement.Length; i += 12)
        {
            int target = Luma(ordinary[i], ordinary[i + 1], ordinary[i + 2]);
            int source = Luma(replacement[i], replacement[i + 1], replacement[i + 2]);
            if (Math.Min(target, source) < 24 || Math.Max(target, source) > 232) continue;
            sourceHistogram[source]++;
            targetHistogram[target]++;
            samples++;
        }
        if (samples == 0) return (0, 0, 1);
        int sourceRange = Percentile(sourceHistogram, samples, 0.8) - Percentile(sourceHistogram, samples, 0.2);
        int targetRange = Percentile(targetHistogram, samples, 0.8) - Percentile(targetHistogram, samples, 0.2);
        double gain = sourceRange >= 8 ? Math.Clamp((double)targetRange / sourceRange, 0.65, 1.5) : 1;
        int sourceMiddle = Percentile(sourceHistogram, samples, 0.5);
        int targetMiddle = Percentile(targetHistogram, samples, 0.5);
        return (sourceMiddle, sourceMiddle + Math.Clamp(targetMiddle - sourceMiddle, -64, 64), gain);

    }

    private static int Percentile(ReadOnlySpan<int> histogram, int count, double fraction)
    {
        int remaining = (int)Math.Ceiling(count * fraction);
        for (int i = 0; i < histogram.Length; i++)
        {
            remaining -= histogram[i];
            if (remaining <= 0) return i;
        }
        return histogram.Length - 1;
    }

    private static int Luma(int r, int g, int b) => (54 * r + 183 * g + 19 * b) >> 8;

    public static void ApplyTone(Span<byte> pixels, (double Source, double Target, double Gain) tone,
        double brightnessStrength, double contrastStrength)
    {
        double gain = Math.Clamp(1 + (tone.Gain - 1) * contrastStrength, 0.4, 2);
        double offset = tone.Source * (1 - gain) + (tone.Target - tone.Source) * brightnessStrength;
        if (gain == 1 && offset == 0) return;
        Span<byte> table = stackalloc byte[256];
        for (int i = 0; i < table.Length; i++)
            table[i] = (byte)Math.Clamp(Math.Round(i * gain + offset), 0, 255);
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = table[pixels[i]];
    }

    public static void ApplyColour(Span<byte> pixels, ImageryColour? settings)
    {
        if (settings is not { } colour || colour == ImageryColour.Neutral) return;
        double light = 128 * Math.Clamp(colour.Lightness, -1, 1);
        double saturation = Math.Clamp(colour.Saturation, 0, 2);
        double warmth = 48 * Math.Clamp(colour.Temperature, -1, 1);
        double tint = 48 * Math.Clamp(colour.Tint, -1, 1);
        for (int i = 0; i < pixels.Length; i += 3)
        {
            double r = pixels[i], g = pixels[i + 1], b = pixels[i + 2];
            double luma = (54 * r + 183 * g + 19 * b) / 256;
            pixels[i] = Channel(luma + (r - luma) * saturation + light + 0.7 * warmth + 0.7 * tint);
            pixels[i + 1] = Channel(luma + (g - luma) * saturation + light - 0.3 * tint);
            pixels[i + 2] = Channel(luma + (b - luma) * saturation + light - warmth + 0.7 * tint);
        }

        static byte Channel(double value) => (byte)Math.Clamp(Math.Round(value), 0, 255);
    }

    public static byte[]? ProtectClearReplacement(byte[] ordinary, byte[] replacement)
    {
        int side = CloudRepair.SampleSize;
        if (!CloudRepair.MayContainCloud(ordinary) && !CloudRepair.MayContainHaze(ordinary)) return null;
        var untouched = new bool[side * side];
        byte[]? clouds = CloudRepair.Detect(ordinary, replacement, untouched);
        byte[]? haze = CloudRepair.DetectHaze(ordinary, replacement, untouched);
        byte[]? dense = CloudRepair.MayContainCloud(ordinary, 96) ? CloudRepair.DetectCloudRegion(ordinary, replacement, untouched) : null;
        if (clouds is null && haze is null && dense is null) return null;

        // Fill a small margin around the cloud and soften beyond it, keeping the whole cloud opaque.
        const int radius = 6, margin = 2;
        var protection = new byte[untouched.Length];
        for (int i = 0; i < protection.Length; i++)
        {
            int bit = 1 << (i % 8);
            if ((((clouds?[i / 8] ?? 0) | (haze?[i / 8] ?? 0) | (dense?[i / 8] ?? 0)) & bit) == 0) continue;
            protection[i] = byte.MaxValue;
            untouched[i] = true;
        }
        Span<byte> weights = stackalloc byte[radius * radius + 1];
        for (int distance = 0; distance < weights.Length; distance++)
        {
            double t = Math.Clamp((radius - Math.Sqrt(distance)) / (radius - margin), 0, 1);
            weights[distance] = (byte)Math.Round(byte.MaxValue * t * t * (3 - 2 * t));
        }
        for (int i = 0; i < protection.Length; i++)
        {
            if (!untouched[i]) continue;
            int x = i % side, y = i / side;
            if ((x == 0 || untouched[i - 1]) && (x == side - 1 || untouched[i + 1])
                && (y == 0 || untouched[i - side]) && (y == side - 1 || untouched[i + side])) continue;
            for (int dy = -radius; dy <= radius; dy++)
            for (int dx = -radius; dx <= radius; dx++)
            {
                int px = x + dx, py = y + dy, distance = dx * dx + dy * dy;
                if ((uint)px >= side || (uint)py >= side || distance >= weights.Length) continue;
                int near = py * side + px;
                protection[near] = Math.Max(protection[near], weights[distance]);
            }
        }
        return protection;
    }

    public static void BlendEdges(Span<byte> replacement, ReadOnlySpan<byte> ordinary, int size,
        double widthFraction, TransitionEdge[] edges, byte[]? protection = null, bool matchEdgeColour = true)
    {
        int width = Math.Clamp((int)Math.Round(size * widthFraction), 0, size / 2);
        if (width == 0 || edges.Length == 0) return;
        double widthSquared = width * width;
        double[] north = Along(ImageSide.North), east = Along(ImageSide.East);
        double[] south = Along(ImageSide.South), west = Along(ImageSide.West);

        Span<double> offset = stackalloc double[3];
        offset.Clear();
        int samples = 0;
        for (int y = 0; matchEdgeColour && y < size; y += 8)
        for (int x = 0; x < size; x += 8)
        {
            if (DistanceSquared(x, y) >= widthSquared || Opacity(x, y) > 0) continue;
            int i = (y * size + x) * 3;
            int red = ordinary[i] - replacement[i];
            int green = ordinary[i + 1] - replacement[i + 1];
            int blue = ordinary[i + 2] - replacement[i + 2];
            // Avoid using severely mismatched pixels to estimate the local colour difference.
            if (Math.Abs(red) > 48 || Math.Abs(green) > 48 || Math.Abs(blue) > 48) continue;
            offset[0] += red;
            offset[1] += green;
            offset[2] += blue;
            samples++;
        }

        if (samples > 0)
            for (int channel = 0; channel < offset.Length; channel++)
                offset[channel] = Math.Clamp(offset[channel] / samples, -24, 24);

        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            if (x >= width && x < size - width && y >= width && y < size - width) continue;
            double distanceSquared = DistanceSquared(x, y);
            if (distanceSquared >= widthSquared) continue;
            double t = Math.Sqrt(distanceSquared) / width;
            double weight = Math.Max(t * t * (3 - 2 * t), Opacity(x, y));
            if (weight >= 1) continue;
            int i = (y * size + x) * 3;
            for (int channel = 0; channel < 3; channel++)
            {
                double adjusted = Math.Clamp(replacement[i + channel] + offset[channel] * (1 - weight), 0, 255);
                replacement[i + channel] = (byte)Math.Round(ordinary[i + channel] * (1 - weight) + adjusted * weight);
            }
        }

        double Opacity(int x, int y)
        {
            if (protection is null) return 0;
            int side = CloudRepair.SampleSize;
            double sx = Math.Clamp((x + 0.5) * side / size - 0.5, 0, side - 1);
            double sy = Math.Clamp((y + 0.5) * side / size - 0.5, 0, side - 1);
            int x0 = (int)sx, y0 = (int)sy, x1 = Math.Min(x0 + 1, side - 1), y1 = Math.Min(y0 + 1, side - 1);
            double wx = sx - x0, wy = sy - y0;
            return ((protection[y0 * side + x0] * (1 - wx) + protection[y0 * side + x1] * wx) * (1 - wy)
                + (protection[y1 * side + x0] * (1 - wx) + protection[y1 * side + x1] * wx) * wy) / 255;
        }

        double[] Along(ImageSide side)
        {
            var distances = new double[size];
            Array.Fill(distances, widthSquared);
            foreach (var edge in edges.Where(edge => edge.Side == side))
            {
                double start = edge.Start * size, end = edge.End * size;
                for (int i = 0; i < size; i++)
                {
                    double along = Math.Max(0, Math.Max(start - i - 0.5, i + 0.5 - end));
                    distances[i] = Math.Min(distances[i], along * along);
                }
            }
            return distances;
        }

        double DistanceSquared(int x, int y)
        {
            double right = size - 1 - x, bottom = size - 1 - y;
            return Math.Min(Math.Min(north[x] + (double)y * y, south[x] + bottom * bottom),
                Math.Min(west[y] + (double)x * x, east[y] + right * right));
        }
    }
}
