namespace OrthoStreamXP.Textures;

/// <summary>Excludes visibly snow-covered parts of a candidate before they become cloud or shadow patches.</summary>
internal static class SnowInImagery
{
    public static byte[]? RemoveSnow(byte[] candidate, byte[] original, byte[] mask)
    {
        const int side = CloudRepair.SampleSize, cell = 16, across = side / cell, feather = 4;
        Span<int> snow = stackalloc int[across * across];
        snow.Clear();
        int snowPixels = 0, greyPixels = 0, colouredOriginal = 0;
        for (int y = 0; y < side; y++)
        for (int x = 0; x < side; x++)
        {
            int pixel = (y * side + x) * 3;
            if (LooksLikeSnow(candidate, pixel))
            {
                snow[y / cell * across + x / cell]++;
                snowPixels++;
            }
            if (Spread(candidate, pixel) <= 10) greyPixels++;
            if (Spread(original, pixel) >= 24) colouredOriginal++;
        }
        int pixels = side * side;
        // A mostly snowy or monochrome acquisition will create a seasonal seam even in its darker parts.
        if (snowPixels * 100 >= pixels * 44 || (greyPixels * 100 >= pixels * 82 && colouredOriginal * 100 >= pixels * 18))
            return null;

        Span<bool> winter = stackalloc bool[snow.Length];
        for (int y = 0; y < across; y++)
        for (int x = 0; x < across; x++)
        {
            int at = y * across + x;
            bool adjacent = (x > 0 && snow[at - 1] >= 68) || (x + 1 < across && snow[at + 1] >= 68)
                || (y > 0 && snow[at - across] >= 68) || (y + 1 < across && snow[at + across] >= 68);
            winter[at] = snow[at] >= 160 || (snow[at] >= 92 && adjacent);
        }

        byte[]? filtered = null;
        for (int y = 0; y < side; y++)
        for (int x = 0; x < side; x++)
        {
            int at = y * side + x, bit = 1 << (at % 8);
            if ((mask[at / 8] & bit) == 0) continue;
            bool snowy = false;
            // Leave room for the soft edge of the repair so it cannot feather into a snowy donor cell.
            for (int row = Math.Max(0, y - feather) / cell; row <= Math.Min(side - 1, y + feather) / cell && !snowy; row++)
            for (int col = Math.Max(0, x - feather) / cell; col <= Math.Min(side - 1, x + feather) / cell; col++)
                if (winter[row * across + col]) { snowy = true; break; }

            if (!snowy && snow[y / cell * across + x / cell] >= 36 &&
                LooksLikeSnow(candidate, at * 3))
                snowy = (x > 0 && LooksLikeSnow(candidate, (at - 1) * 3))
                    && (x + 1 < side && LooksLikeSnow(candidate, (at + 1) * 3))
                    && (y > 0 && LooksLikeSnow(candidate, (at - side) * 3))
                    && (y + 1 < side && LooksLikeSnow(candidate, (at + side) * 3));
            if (!snowy) continue;
            filtered ??= (byte[])mask.Clone();
            filtered[at / 8] &= (byte)~bit;
        }
        return filtered is null ? mask : filtered.AsSpan().ContainsAnyExcept((byte)0) ? filtered : null;
    }

    private static bool LooksLikeSnow(byte[] rgb, int pixel)
    {
        int r = rgb[pixel], g = rgb[pixel + 1], b = rgb[pixel + 2];
        int min = Math.Min(r, Math.Min(g, b)), max = Math.Max(r, Math.Max(g, b));
        return min >= 142 && max - min <= 32 && b + 12 >= r;
    }

    private static int Spread(byte[] rgb, int pixel) =>
        Math.Max(rgb[pixel], Math.Max(rgb[pixel + 1], rgb[pixel + 2]))
        - Math.Min(rgb[pixel], Math.Min(rgb[pixel + 1], rgb[pixel + 2]));
}
