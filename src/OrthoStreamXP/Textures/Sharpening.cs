using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace OrthoStreamXP.Textures;

/// <summary>
/// The sharpening of the photos as a texture is built, before its smaller levels and BC1: an unsharp mask on the
/// brightness (a Gaussian of 1 px), its change added to red, green and blue alike so edges get no colour fringes. The
/// strength is of a scale whose 100 % is an amount of 1.5, fixed by the kind of texture: the wide areas' (ZL16, from
/// coarser imagery) at 100 %, the airports' (ZL18 and finer) at 60 %: roofs, field edges and tree crowns crisper, no
/// visible halos (the samples of 2026-11-18). Integer arithmetic, in place, in bands of rows.
/// </summary>
internal static class Sharpening
{
    /// <summary>The strength of the wide areas' textures (below ZL18), of the scale whose 100 % is an unsharp-mask amount of 1.5.</summary>
    public const double AreaStrength = 1.0;

    /// <summary>The strength of the airports' textures (ZL18 and finer): their finer imagery needs less.</summary>
    public const double AirportStrength = 0.6;

    /// <summary>The strength for a texture of <paramref name="fileZoom"/>.</summary>
    public static double StrengthFor(int fileZoom) => TextureResolution.IsAirport(fileZoom) ? AirportStrength : AreaStrength;

    /// <summary>The unsharp-mask amount of 100 % strength.</summary>
    private const double FullAmount = 1.5;

    /// <summary>The Gaussian (sigma 1 px) over 7 pixels, in 1/1024.</summary>
    private static readonly int[] Kernel = [5, 55, 248, 408, 248, 55, 5];

    private const int Radius = 3, Taps = 2 * Radius + 1, KernelShift = 10;

    /// <summary>Rows per band a worker sharpens at a time.</summary>
    private const int BandRows = 64;

    /// <summary>Sharpens a tightly packed RGB image in place at <paramref name="strength"/> (0 to 1, see <see cref="StrengthFor"/>).</summary>
    /// <param name="buffers">
    /// Where the brightness picture (a third of the image: 16 MB at 4096 px) comes from: the builds' own pool, held to its
    /// capacity and let go when idle or when memory runs short. Without it, the shared array pool, which keeps such
    /// arrays per processor core until a full collection trims them.
    /// </param>
    public static void Apply(byte[] rgb, int width, int height, int workers, double strength, BuildBufferPool? buffers = null)
    {
        if (rgb.Length < width * height * 3) throw new ArgumentException("The image is smaller than its size", nameof(rgb));
        ArgumentOutOfRangeException.ThrowIfLessThan(strength, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(strength, 1);
        int amount = (int)Math.Round(FullAmount * strength * 256); // in 1/256: 60 % = 230, 100 % = 384
        if (width < 1 || height < 1 || amount == 0) return;
        byte[] luma = buffers?.Rent(width * height) ?? ArrayPool<byte>.Shared.Rent(width * height);
        try
        {
            // The brightness of every pixel first: a band changes its own rows while its neighbours still read theirs.
            int bands = (height + BandRows - 1) / BandRows;
            ForEach(bands, workers, band =>
            {
                for (int y = band * BandRows, end = Math.Min(height, y + BandRows); y < end; y++)
                for (int x = 0, i = y * width; x < width; x++, i++)
                    luma[i] = (byte)((54 * rgb[i * 3] + 183 * rgb[i * 3 + 1] + 19 * rgb[i * 3 + 2] + 128) >> 8);
            });
            ForEach(bands, workers, band => Band(rgb, luma, width, height, band * BandRows, Math.Min(height, (band + 1) * BandRows), amount));
        }
        finally
        {
            if (buffers is not null) buffers.Return(luma);
            else ArrayPool<byte>.Shared.Return(luma);
        }
    }

    private static void ForEach(int count, int workers, Action<int> body)
    {
        if (workers <= 1 || count == 1)
            for (int i = 0; i < count; i++) body(i);
        else
            Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = workers }, body);
    }

    /// <summary>Rows <paramref name="first"/> to <paramref name="end"/>: the vertical pass over a ring of 7 horizontally blurred rows.</summary>
    private static void Band(byte[] rgb, byte[] luma, int width, int height, int first, int end, int amount)
    {
        int[] ring = ArrayPool<int>.Shared.Rent(Taps * width);
        Span<int> held = stackalloc int[Taps];
        held.Fill(-1);
        try
        {
            for (int y = first; y < end; y++)
            {
                for (int d = -Radius; d <= Radius; d++)
                {
                    int source = Math.Clamp(y + d, 0, height - 1), slot = source % Taps;
                    if (held[slot] == source) continue;
                    Horizontal(luma.AsSpan(source * width, width), ring.AsSpan(slot * width, width));
                    held[slot] = source;
                }
                Sharpen(rgb, luma, ring, width, height, y, amount);
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(ring);
        }
    }

    /// <summary>One row of brightness blurred along the row, in 1/1024; the edges repeat their last pixel.</summary>
    private static void Horizontal(ReadOnlySpan<byte> row, Span<int> blurred)
    {
        int width = row.Length, x = 0;
        for (; x < Math.Min(Radius, width); x++) blurred[x] = HorizontalAt(row, x);
        if (Vector256.IsHardwareAccelerated)
        {
            // Eight pixels at a time where all seven taps are inside the row (the kernel is symmetric; integer sums, so
            // the order they are added in changes nothing).
            ref byte start = ref MemoryMarshal.GetReference(row);
            ref int target = ref MemoryMarshal.GetReference(blurred);
            for (; x + 8 + Radius <= width; x += 8)
            {
                ref byte at = ref Unsafe.Add(ref start, x - Radius);
                Vector256<int> sum = (Eight(ref at) + Eight(ref Unsafe.Add(ref at, 6))) * 5
                                     + (Eight(ref Unsafe.Add(ref at, 1)) + Eight(ref Unsafe.Add(ref at, 5))) * 55
                                     + (Eight(ref Unsafe.Add(ref at, 2)) + Eight(ref Unsafe.Add(ref at, 4))) * 248
                                     + Eight(ref Unsafe.Add(ref at, 3)) * 408;
                sum.StoreUnsafe(ref target, (nuint)x);
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            ref byte start = ref MemoryMarshal.GetReference(row);
            ref int target = ref MemoryMarshal.GetReference(blurred);
            for (; x + 4 + Radius <= width; x += 4)
            {
                ref byte at = ref Unsafe.Add(ref start, x - Radius);
                Vector128<int> sum = (Four(ref at) + Four(ref Unsafe.Add(ref at, 6))) * 5
                                     + (Four(ref Unsafe.Add(ref at, 1)) + Four(ref Unsafe.Add(ref at, 5))) * 55
                                     + (Four(ref Unsafe.Add(ref at, 2)) + Four(ref Unsafe.Add(ref at, 4))) * 248
                                     + Four(ref Unsafe.Add(ref at, 3)) * 408;
                sum.StoreUnsafe(ref target, (nuint)x);
            }
        }
        for (; x < width; x++) blurred[x] = HorizontalAt(row, x);
    }

    /// <summary>The blurred brightness at one pixel of a row, the edges repeating their last pixel.</summary>
    private static int HorizontalAt(ReadOnlySpan<byte> row, int x)
    {
        int width = row.Length, sum = 0;
        if (x >= Radius && x < width - Radius)
            for (int k = 0; k < Taps; k++) sum += Kernel[k] * row[x - Radius + k];
        else
            for (int k = 0; k < Taps; k++) sum += Kernel[k] * row[Math.Clamp(x - Radius + k, 0, width - 1)];
        return sum;
    }

    /// <summary>Eight bytes from <paramref name="source"/> on as eight ints (the caller keeps them within the row).</summary>
    private static Vector256<int> Eight(ref byte source)
    {
        Vector128<ushort> words = Vector128.WidenLower(Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<ulong>(ref source)).AsByte());
        return Vector256.Create(Vector128.WidenLower(words), Vector128.WidenUpper(words)).AsInt32();
    }

    /// <summary>Four bytes from <paramref name="source"/> as ints. Only the initialized lanes survive both widens.</summary>
    private static Vector128<int> Four(ref byte source)
    {
        Vector128<byte> bytes = Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<uint>(ref source)).AsByte();
        return Vector128.WidenLower(Vector128.WidenLower(bytes)).AsInt32();
    }

    /// <summary>Row <paramref name="y"/>: each pixel moved away from its blurred brightness by the amount (in 1/256), red, green and blue alike.</summary>
    [SkipLocalsInit]
    private static void Sharpen(byte[] rgb, byte[] luma, int[] ring, int width, int height, int y, int amount)
    {
        Span<int> offsets = stackalloc int[Taps];
        for (int d = -Radius; d <= Radius; d++) offsets[d + Radius] = Math.Clamp(y + d, 0, height - 1) % Taps * width;
        int rowStart = y * width, x = 0;
        // The 32-bit vector lanes evaluate (difference * amount + 2^27) >> 28 exactly by splitting the
        // difference into a signed high part and the low 12 bits. With D = hi * 2^12 + lo (0 <= lo < 2^12),
        // floor((D a + 2^27) / 2^28) = floor((hi a + floor((lo a + 2^27) / 2^12)) / 2^16).
        if (Vector256.IsHardwareAccelerated)
        {
            Span<int> deltas = stackalloc int[8];
            ref int ringStart = ref MemoryMarshal.GetArrayDataReference(ring);
            ref byte lumaRow = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(luma), rowStart);
            Vector256<int> round = Vector256.Create(1 << (2 * KernelShift + 7)), low = Vector256.Create((1 << 12) - 1);
            for (; x + 8 <= width; x += 8)
            {
                Vector256<int> blurred = (Ring(ref ringStart, offsets[0] + x) + Ring(ref ringStart, offsets[6] + x)) * 5
                                         + (Ring(ref ringStart, offsets[1] + x) + Ring(ref ringStart, offsets[5] + x)) * 55
                                         + (Ring(ref ringStart, offsets[2] + x) + Ring(ref ringStart, offsets[4] + x)) * 248
                                         + Ring(ref ringStart, offsets[3] + x) * 408;
                Vector256<int> difference = Vector256.ShiftLeft(Eight(ref Unsafe.Add(ref lumaRow, x)), 2 * KernelShift) - blurred;
                Vector256<int> high = Vector256.ShiftRightArithmetic(difference, 12) * amount;
                Vector256<int> part = Vector256.ShiftRightArithmetic((difference & low) * amount + round, 12);
                Vector256.ShiftRightArithmetic(high + part, 16).CopyTo(deltas);
                for (int i = 0; i < 8; i++)
                {
                    int delta = deltas[i];
                    if (delta == 0) continue;
                    int at = (rowStart + x + i) * 3;
                    rgb[at] = Clamp(rgb[at] + delta);
                    rgb[at + 1] = Clamp(rgb[at + 1] + delta);
                    rgb[at + 2] = Clamp(rgb[at + 2] + delta);
                }
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            Span<int> deltas = stackalloc int[4];
            ref int ringStart = ref MemoryMarshal.GetArrayDataReference(ring);
            ref byte lumaRow = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(luma), rowStart);
            Vector128<int> round = Vector128.Create(1 << (2 * KernelShift + 7));
            Vector128<int> low = Vector128.Create((1 << 12) - 1);
            for (; x + 4 <= width; x += 4)
            {
                Vector128<int> blurred = (Ring4(ref ringStart, offsets[0] + x) + Ring4(ref ringStart, offsets[6] + x)) * 5
                                         + (Ring4(ref ringStart, offsets[1] + x) + Ring4(ref ringStart, offsets[5] + x)) * 55
                                         + (Ring4(ref ringStart, offsets[2] + x) + Ring4(ref ringStart, offsets[4] + x)) * 248
                                         + Ring4(ref ringStart, offsets[3] + x) * 408;
                Vector128<int> difference = Vector128.ShiftLeft(Four(ref Unsafe.Add(ref lumaRow, x)), 2 * KernelShift) - blurred;
                Vector128<int> high = Vector128.ShiftRightArithmetic(difference, 12) * amount;
                Vector128<int> part = Vector128.ShiftRightArithmetic((difference & low) * amount + round, 12);
                Vector128.ShiftRightArithmetic(high + part, 16).CopyTo(deltas);
                for (int i = 0; i < 4; i++)
                {
                    int delta = deltas[i];
                    if (delta == 0) continue;
                    int at = (rowStart + x + i) * 3;
                    rgb[at] = Clamp(rgb[at] + delta);
                    rgb[at + 1] = Clamp(rgb[at + 1] + delta);
                    rgb[at + 2] = Clamp(rgb[at + 2] + delta);
                }
            }
        }
        for (; x < width; x++)
        {
            int blurred = 0; // in 1/2^20
            for (int k = 0; k < Taps; k++) blurred += Kernel[k] * ring[offsets[k] + x];
            int difference = (luma[rowStart + x] << (2 * KernelShift)) - blurred;
            int delta = (int)(((long)difference * amount + (1L << (2 * KernelShift + 7))) >> (2 * KernelShift + 8));
            if (delta == 0) continue;
            int at = (rowStart + x) * 3;
            rgb[at] = Clamp(rgb[at] + delta);
            rgb[at + 1] = Clamp(rgb[at + 1] + delta);
            rgb[at + 2] = Clamp(rgb[at + 2] + delta);
        }

        static Vector256<int> Ring(ref int start, int index) => Vector256.LoadUnsafe(ref start, (nuint)index);
        static Vector128<int> Ring4(ref int start, int index) => Vector128.LoadUnsafe(ref start, (nuint)index);
    }

    private static byte Clamp(int value) => (byte)Math.Clamp(value, 0, 255);
}
