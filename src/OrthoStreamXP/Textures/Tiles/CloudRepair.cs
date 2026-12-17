namespace OrthoStreamXP.Textures;

/// <summary>Detects clouds and nearby shadows by comparing RGB imagery from another acquisition.</summary>
internal static class CloudRepair
{
    public const int SampleSize = 256;

    public static bool MayContainCloud(byte[] rgb, int minimum = 32)
    {
        int count = 0;
        for (int i = 0; i < SampleSize * SampleSize * 3; i += 3)
            if (Cloud(rgb, i) && ++count >= minimum) return true;
        return false;
    }

    public static bool MayContainHaze(byte[] rgb, int minimum = 1200)
    {
        int count = 0;
        for (int i = 0; i < SampleSize * SampleSize * 3; i += 3)
            if (Haze(rgb, i) && ++count >= minimum) return true;
        return false;
    }

    public static byte[]? DetectHaze(byte[] original, byte[] alternative, bool[] repaired)
    {
        int n = SampleSize;
        var mask = new byte[n * n / 8];
        int found = 0;
        for (int y = 1; y < n - 1; y++)
        for (int x = 1; x < n - 1; x++)
        {
            int at = y * n + x, i = at * 3;
            if (repaired[at] || !Haze(original, i) || Haze(alternative, i) ||
                Luma(original, i) - Luma(alternative, i) < 30 ||
                !Haze(original, i - 3) || !Haze(original, i + 3) ||
                !Haze(original, i - 3 * n) || !Haze(original, i + 3 * n)) continue;
            mask[at / 8] |= (byte)(1 << (at % 8));
            found++;
        }
        return found >= 400 ? mask : null;
    }

    public static (double X, double Y) CloudiestPoint(byte[] rgb)
    {
        const int block = 32;
        int best = 0, bestX = SampleSize / 2, bestY = SampleSize / 2;
        for (int y = 0; y < SampleSize; y += block)
        for (int x = 0; x < SampleSize; x += block)
        {
            int count = 0;
            for (int row = y; row < y + block; row++)
            for (int col = x; col < x + block; col++)
                if (Cloud(rgb, (row * SampleSize + col) * 3)) count++;
            if (count <= best) continue;
            (best, bestX, bestY) = (count, x + block / 2, y + block / 2);
        }
        return ((double)bestX / SampleSize, (double)bestY / SampleSize);
    }

    public static byte[]? DetectCloudRegion(byte[] original, byte[] alternative, bool[] repaired)
    {
        int n = SampleSize;
        byte[] packed = new byte[n * n / 8];
        var visited = new bool[n * n];
        var pending = new Queue<int>();
        var region = new List<int>();
        bool accepted = false;
        for (int at = 0; at < n * n; at++)
        {
            if (visited[at] || repaired[at] || !Cloud(original, at * 3)) continue;
            int cores = 0, clean = 0;
            region.Clear();
            Visit(at);
            while (pending.TryDequeue(out int pixel))
            {
                region.Add(pixel);
                int i = pixel * 3;
                if (Cloud(original, i))
                {
                    cores++;
                    if (GroundVisible(i, 30)) clean++;
                }
                int x = pixel % n, y = pixel / n;
                if (x > 0) Visit(pixel - 1);
                if (x + 1 < n) Visit(pixel + 1);
                if (y > 0) Visit(pixel - n);
                if (y + 1 < n) Visit(pixel + n);
            }
            if (cores < 24 || clean * 4 < cores * 3) continue;
            accepted = true;
            foreach (int pixel in region)
                if (GroundVisible(pixel * 3, 20)) Set(pixel);

            void Visit(int pixel)
            {
                if (visited[pixel] || repaired[pixel] || !Haze(original, pixel * 3)) return;
                visited[pixel] = true;
                pending.Enqueue(pixel);
            }
        }
        if (!accepted) return null;
        byte[] cloudMask = (byte[])packed.Clone();
        const int shadowDistance = 8;
        for (int at = 0; at < n * n; at++)
        {
            int i = at * 3;
            if (repaired[at] || Luma(original, i) >= 76 || Luma(alternative, i) - Luma(original, i) <= 42 ||
                Cloud(alternative, i) || alternative[i + 1] <= alternative[i + 2] + 8) continue;
            int x = at % n, y = at / n;
            for (int dy = -shadowDistance; dy <= shadowDistance; dy++)
            for (int dx = -shadowDistance; dx <= shadowDistance; dx++)
            {
                int px = x + dx, py = y + dy;
                if ((uint)px >= n || (uint)py >= n || dx * dx + dy * dy > shadowDistance * shadowDistance) continue;
                int near = py * n + px;
                if ((cloudMask[near / 8] & (1 << (near % 8))) != 0)
                    Set(at);
            }
        }
        return packed;

        bool GroundVisible(int i, int threshold) => !Cloud(alternative, i) &&
            Luma(original, i) - Luma(alternative, i) >= threshold;
        void Set(int at) => packed[at / 8] |= (byte)(1 << (at % 8));
    }

    public static byte[]? Detect(byte[] sample, byte[] comparison, bool[] repaired)
    {
        int n = SampleSize;
        var clouds = new bool[n * n];
        int count = 0;
        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            int at = y * n + x, i = at * 3;
            if (repaired[at] || !Cloud(sample, i) || Cloud(comparison, i) || Luma(sample, i) - Luma(comparison, i) < 38) continue;
            if (!Cloud(sample, (y * n + Math.Max(0, x - 1)) * 3) ||
                !Cloud(sample, (y * n + Math.Min(n - 1, x + 1)) * 3) ||
                !Cloud(sample, (Math.Max(0, y - 1) * n + x) * 3) ||
                !Cloud(sample, (Math.Min(n - 1, y + 1) * n + x) * 3)) continue;
            clouds[at] = true;
            count++;
        }
        var mask = new bool[clouds.Length];
        if (count >= 24) Array.Copy(clouds, mask, clouds.Length);
        else Array.Clear(clouds);
        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            if (clouds[y * n + x]) continue;
            int i = (y * n + x) * 3;
            bool brightFringe = Haze(sample, i) && !Cloud(comparison, i) && Luma(sample, i) - Luma(comparison, i) >= 22;
            bool shadow = Luma(sample, i) < 76 && Luma(comparison, i) - Luma(sample, i) > 42 &&
                !Cloud(comparison, i) && comparison[i + 1] > comparison[i + 2] + 8;
            if (!brightFringe && !shadow) continue;
            int radius = brightFringe ? 5 : 8;
            for (int dy = -radius; dy <= radius && !mask[y * n + x]; dy++)
            for (int dx = -radius; dx <= radius; dx++)
            {
                int px = x + dx, py = y + dy;
                if ((uint)px >= n || (uint)py >= n || !clouds[py * n + px]) continue;
                mask[y * n + x] = true;
                break;
            }
        }

        for (int i = 0; i < mask.Length; i++) mask[i] &= !repaired[i];
        if (!mask.Contains(true)) return null;
        byte[] packed = new byte[mask.Length / 8];
        for (int i = 0; i < mask.Length; i++)
            if (mask[i]) packed[i / 8] |= (byte)(1 << (i % 8));
        return packed;
    }

    public static byte[]? DetectSelectedClouds(byte[] original, byte[] alternative, bool[] repaired)
    {
        const int side = SampleSize;
        const byte reach = 7;
        var seeds = new bool[side * side];
        var distance = new byte[seeds.Length];
        Array.Fill(distance, reach);
        for (int at = 0; at < seeds.Length; at++)
        {
            int i = at * 3;
            int min = Math.Min(original[i], Math.Min(original[i + 1], original[i + 2]));
            int max = Math.Max(original[i], Math.Max(original[i + 1], original[i + 2]));
            seeds[at] = !repaired[at] && !Cloud(alternative, i) &&
                ((min >= 140 && max - min <= 45) || (min >= 125 && max - min <= 23))
                && Luma(original, i) - Luma(alternative, i) >= 30;
        }
        var pending = new Queue<int>();
        for (int at = 0; at < seeds.Length; at++)
        {
            if (!seeds[at]) continue;
            int x = at % side, y = at / side, nearby = 0;
            for (int row = Math.Max(0, y - 2); row <= Math.Min(side - 1, y + 2); row++)
            for (int col = Math.Max(0, x - 2); col <= Math.Min(side - 1, x + 2); col++)
                if (seeds[row * side + col]) nearby++;
            if (nearby < 5) continue;
            distance[at] = 0;
            pending.Enqueue(at);
        }
        if (pending.Count == 0) return null;

        var mask = new byte[seeds.Length / 8];
        while (pending.TryDequeue(out int at))
        {
            mask[at / 8] |= (byte)(1 << (at % 8));
            byte next = (byte)(distance[at] + 1);
            if (next >= reach) continue;
            int x = at % side, y = at / side;
            if (x > 0) Visit(at - 1, next);
            if (x + 1 < side) Visit(at + 1, next);
            if (y > 0) Visit(at - side, next);
            if (y + 1 < side) Visit(at + side, next);
        }
        return mask;

        void Visit(int at, byte next)
        {
            if (distance[at] <= next || repaired[at]) return;
            int i = at * 3;
            int min = Math.Min(original[i], Math.Min(original[i + 1], original[i + 2]));
            int max = Math.Max(original[i], Math.Max(original[i + 1], original[i + 2]));
            if (min < 100 || max - min > 43 || Cloud(alternative, i) || Luma(original, i) - Luma(alternative, i) < 18)
                return;
            distance[at] = next;
            pending.Enqueue(at);
        }
    }

    public static byte[]? ExtendShadows(byte[] original, byte[] current, byte[] alternative, bool[] repaired,
        byte[]? mask, byte[] cloudAnchors, bool extend = true, byte reach = 20)
    {
        if (mask is null && !cloudAnchors.AsSpan().ContainsAnyExcept((byte)0)) return null;
        int side = SampleSize;
        var distance = new byte[repaired.Length];
        Array.Fill(distance, reach);
        var pending = new Queue<int>();
        for (int at = 0; at < distance.Length; at++)
        {
            int bit = 1 << (at % 8), i = at * 3;
            if (mask is not null && (mask[at / 8] & bit) != 0 && Haze(original, i) &&
                Luma(original, i) - Luma(alternative, i) >= 20)
                cloudAnchors[at / 8] |= (byte)bit;
            if ((cloudAnchors[at / 8] & bit) == 0) continue;
            distance[at] = 0;
            pending.Enqueue(at);
        }
        if (!extend || pending.Count == 0) return mask;
        while (pending.TryDequeue(out int at))
        {
            byte next = (byte)(distance[at] + 1);
            if (next >= reach) continue;
            int x = at % side, y = at / side;
            if (x > 0) Visit(at - 1, next);
            if (x + 1 < side) Visit(at + 1, next);
            if (y > 0) Visit(at - side, next);
            if (y + 1 < side) Visit(at + side, next);
        }
        byte[]? result = mask;
        for (int at = 0; at < distance.Length; at++)
        {
            if (!Candidate(at)) continue;
            int x = at % side, y = at / side;
            int neighbours = 0;
            if (x > 0 && Candidate(at - 1)) neighbours++;
            if (x + 1 < side && Candidate(at + 1)) neighbours++;
            if (y > 0 && Candidate(at - side)) neighbours++;
            if (y + 1 < side && Candidate(at + side)) neighbours++;
            if (neighbours < 2) continue;
            if (ReferenceEquals(result, mask))
                result = mask is null ? new byte[cloudAnchors.Length] : (byte[])mask.Clone();
            result![at / 8] |= (byte)(1 << (at % 8));
        }
        return result;

        void Visit(int at, byte next)
        {
            if (distance[at] <= next) return;
            distance[at] = next;
            pending.Enqueue(at);
        }

        bool Candidate(int at)
        {
            if (repaired[at] || distance[at] >= reach) return false;
            int i = at * 3;
            int dark = Luma(current, i), ground = Luma(alternative, i);
            return dark < 104 && ground - dark >= 22 && dark * 100 <= ground * 78
                && !Cloud(alternative, i) && alternative[i + 1] > alternative[i + 2] + 7;
        }
    }

    public static void Apply(byte[] original, byte[] alternative, int size, byte[] sample, byte[] comparison,
        bool[] repaired, byte[] packed)
    {
        int n = SampleSize;
        var mask = new bool[n * n];
        for (int i = 0; i < mask.Length; i++)
            mask[i] = (packed[i / 8] & (1 << (i % 8))) != 0;
        const int feather = 4;
        var distances = new byte[mask.Length];
        Array.Fill(distances, (byte)(feather * feather));
        var alpha = new byte[mask.Length];
        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            int at = y * n + x;
            if (repaired[at]) continue;
            if (!mask[at]) continue;
            alpha[at] = byte.MaxValue;
            if ((x == 0 || mask[at - 1]) && (x + 1 == n || mask[at + 1]) &&
                (y == 0 || mask[at - n]) && (y + 1 == n || mask[at + n])) continue;
            for (int dy = -feather; dy <= feather; dy++)
            for (int dx = -feather; dx <= feather; dx++)
            {
                int distance = dx * dx + dy * dy, px = x + dx, py = y + dy;
                if ((uint)px >= n || (uint)py >= n) continue;
                int near = py * n + px;
                if (!mask[near] && !repaired[near] && distance < distances[near])
                    distances[near] = (byte)distance;
            }
        }
        for (int at = 0; at < alpha.Length; at++)
        {
            if (distances[at] == feather * feather) continue;
            double t = 1 - Math.Sqrt(distances[at]) / feather;
            alpha[at] = (byte)Math.Round(byte.MaxValue * t * t * (3 - 2 * t));
        }

        int leftEdge = n, rightEdge = -1, topEdge = n, bottomEdge = -1;
        for (int at = 0; at < alpha.Length; at++)
        {
            if (alpha[at] == 0) continue;
            leftEdge = Math.Min(leftEdge, at % n);
            rightEdge = Math.Max(rightEdge, at % n);
            topEdge = Math.Min(topEdge, at / n);
            bottomEdge = Math.Max(bottomEdge, at / n);
        }
        if (rightEdge < 0) return;
        int x0 = Math.Max(0, (leftEdge - 1) * size / n), x1 = Math.Min(size, (int)Math.Ceiling((rightEdge + 2.0) * size / n));
        int y0 = Math.Max(0, (topEdge - 1) * size / n), y1 = Math.Min(size, (int)Math.Ceiling((bottomEdge + 2.0) * size / n));
        byte[]? tone = MatchBoundary(sample, comparison, mask, repaired, alpha);
        var columns = new (int Left, int Right, double Weight)[x1 - x0];
        for (int x = x0; x < x1; x++)
        {
            double sx = Math.Clamp((x + 0.5) * n / size - 0.5, 0, n - 1);
            int left = (int)sx;
            columns[x - x0] = (left, Math.Min(left + 1, n - 1), sx - left);
        }
        for (int y = y0; y < y1; y++)
        {
            double sy = Math.Clamp((y + 0.5) * n / size - 0.5, 0, n - 1);
            int top = (int)sy, bottom = Math.Min(top + 1, n - 1);
            double wy = sy - top;
            for (int x = x0; x < x1; x++)
            {
                var (left, right, wx) = columns[x - x0];
                double a = ((alpha[top * n + left] * (1 - wx) + alpha[top * n + right] * wx) * (1 - wy)
                    + (alpha[bottom * n + left] * (1 - wx) + alpha[bottom * n + right] * wx) * wy) / 255;
                if (a == 0) continue;
                int i = (y * size + x) * 3;
                for (int c = 0; c < 3; c++)
                {
                    int source = tone is null ? alternative[i + c] : tone[c * 256 + alternative[i + c]];
                    original[i + c] = (byte)Math.Round(original[i + c] * (1 - a) + source * a);
                }
            }
        }
        for (int i = 0; i < repaired.Length; i++) repaired[i] |= mask[i];
    }

    private static byte[]? MatchBoundary(byte[] original, byte[] alternative, bool[] mask, bool[] repaired, byte[] alpha)
    {
        int n = SampleSize;
        var target = new List<byte>();
        var source = new List<byte>();
        for (int at = 0; at < mask.Length; at++)
        {
            if (alpha[at] > 0) Collect(at, 52);
        }
        if (target.Count < 96)
        {
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                int at = y * n + x;
                if (alpha[at] != 0) continue;
                const int reach = 10;
                if ((x >= reach && alpha[at - reach] > 0) || (x + reach < n && alpha[at + reach] > 0) ||
                    (y >= reach && alpha[at - reach * n] > 0) || (y + reach < n && alpha[at + reach * n] > 0))
                    Collect(at, 68);
            }
        }
        // A cloud can reach the tile boundary and leave little clean ground in its immediate ring.
        // Use matching clear ground elsewhere in the same texture to avoid inserting it uncorrected.
        if (target.Count < 48)
        {
            for (int y = 0; y < n; y += 4)
            for (int x = 0; x < n; x += 4)
            {
                int at = y * n + x;
                if (alpha[at] == 0) Collect(at, 52);
            }
        }
        if (target.Count < 48) return null;
        byte[] before = source.ToArray(), after = target.ToArray();
        var tone = ImageryReplacement.MeasureTone(before, after);
        ImageryReplacement.ApplyTone(before, tone, 1, 1);
        Span<int> offsets = stackalloc int[3];
        offsets.Clear();
        for (int i = 0; i < before.Length; i++) offsets[i % 3] += after[i] - before[i];
        for (int channel = 0; channel < 3; channel++)
            offsets[channel] = Math.Clamp(offsets[channel] / (before.Length / 3), -24, 24);
        byte[] table = new byte[3 * 256];
        for (int i = 0; i < table.Length; i++) table[i] = (byte)(i % 256);
        ImageryReplacement.ApplyTone(table, tone, 1, 1);
        for (int i = 0; i < table.Length; i++)
            table[i] = (byte)Math.Clamp(table[i] + offsets[i / 256], 0, 255);
        return table;

        void Collect(int at, int maxDifference)
        {
            if (mask[at] || repaired[at]) return;
            int i = at * 3;
            if (Haze(original, i) || Haze(alternative, i) ||
                Math.Abs(Luma(original, i) - Luma(alternative, i)) > maxDifference) return;
            for (int channel = 0; channel < 3; channel++)
            {
                target.Add(original[i + channel]);
                source.Add(alternative[i + channel]);
            }
        }
    }

    private static bool Cloud(byte[] image, int i)
    {
        int min = Math.Min(image[i], Math.Min(image[i + 1], image[i + 2]));
        int max = Math.Max(image[i], Math.Max(image[i + 1], image[i + 2]));
        return min >= 186 && max - min <= 32;
    }

    private static bool Haze(byte[] image, int i)
    {
        int min = Math.Min(image[i], Math.Min(image[i + 1], image[i + 2]));
        int max = Math.Max(image[i], Math.Max(image[i + 1], image[i + 2]));
        return min >= 140 && max - min <= 45;
    }

    private static int Luma(byte[] image, int i) => (54 * image[i] + 183 * image[i + 1] + 19 * image[i + 2]) >> 8;
}
