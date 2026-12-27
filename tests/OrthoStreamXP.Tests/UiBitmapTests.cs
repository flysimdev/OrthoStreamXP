using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using OrthoStreamXP.Gui;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class UiBitmapTests(HeadlessSession fixture)
{
    [Fact]
    public Task Odd_width_rgb_is_expanded_without_using_source_padding() => fixture.Dispatch(() =>
    {
        byte[] pixels = [255, 0, 0, 0, 0, 255, 3, 4, 5, 99, 99, 99, 0, 255, 0, 20, 30, 40, 0, 0, 0];
        using var bitmap = UiBitmaps.FromRgb(pixels, 3, 2, 12);
        using (ILockedFramebuffer frame = bitmap.Lock())
        {
            Assert.Equal(PixelFormat.Rgba8888, frame.Format);
            Assert.Equal(new byte[] { 255, 0, 0, 255, 0, 0, 255, 255, 3, 4, 5, 255 }, ReadRow(frame, 0, 12));
            Assert.Equal(new byte[] { 0, 255, 0, 255, 20, 30, 40, 255, 0, 0, 0, 255 }, ReadRow(frame, 1, 12));
        }
        using var png = new MemoryStream();
        bitmap.Save(png);
        png.Position = 0;
        using var decoded = new Bitmap(png);
        Assert.Equal(new PixelSize(3, 2), decoded.PixelSize);
    });

    [Fact]
    public Task Bgra_keeps_channel_order_and_premultiplies_once() => fixture.Dispatch(() =>
    {
        byte[] pixels = [255, 1, 4, 255, 10, 128, 255, 128, 90, 30, 255, 0];
        using var bitmap = UiBitmaps.FromBgra(pixels, 3, 1, 12, straightAlpha: true);
        using ILockedFramebuffer frame = bitmap.Lock();
        Assert.Equal(PixelFormat.Bgra8888, frame.Format);
        Assert.Equal(new byte[] { 255, 1, 4, 255, 5, 64, 128, 128, 0, 0, 0, 0 }, ReadRow(frame, 0, 12));
    });

    [Fact]
    public Task Bad_dimensions_or_source_rows_are_rejected() => fixture.Dispatch(() =>
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => UiBitmaps.FromRgb([], 0, 10, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => UiBitmaps.FromBgra([0, 0, 0, 0], 1, 1, 3));
        Assert.Throws<ArgumentException>(() => UiBitmaps.FromRgb([1, 2, 3], 1, 2, 4));
    });

    private static byte[] ReadRow(ILockedFramebuffer frame, int y, int length)
    {
        var bytes = new byte[length];
        Marshal.Copy(frame.Address + y * frame.RowBytes, bytes, 0, length);
        return bytes;
    }
}
