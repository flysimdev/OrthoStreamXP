using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using OrthoStreamXP.Gui;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class FluentIconTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task All_icons_match_the_pinned_map_and_resolve_in_the_bundled_face(bool dark) => fixture.Dispatch(() =>
    {
        var variant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        Assert.True(Application.Current!.TryFindResource("IconFont", variant, out object? resource));
        var font = Assert.IsType<FontFamily>(resource);
        Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(font), out IGlyphTypeface? face));
        Assert.Equal("FluentSystemIcons-Regular", face!.FamilyName);
        using var stream = AssetLoader.Open(new Uri("avares://orthostreamxp/Gui/Assets/FluentSystemIcons-Regular.json"));
        using var map = JsonDocument.Parse(stream);
        (string Glyph, string Stem)[] icons =
        [
            (Icons.Brightness, "weather_sunny"),
            (Icons.QuietHours, "weather_moon"),
            (Icons.Airplane, "airplane"),
            (Icons.Add, "add"),
            (Icons.Settings, "settings"),
            (Icons.Stop, "stop"),
            (Icons.Search, "search"),
            (Icons.Refresh, "arrow_clockwise"),
            (Icons.Lock, "lock_closed"),
            (Icons.Remove, "subtract"),
            (Icons.CheckMark, "checkmark"),
            (Icons.Delete, "delete"),
            (Icons.Play, "play"),
            (Icons.Pause, "pause"),
            (Icons.GripperBarHorizontal, "drag"),
            (Icons.System, "desktop"),
            (Icons.Globe, "globe"),
            (Icons.Warning, "warning"),
            (Icons.Home, "home"),
            (Icons.MapLayers, "layer"),
            (Icons.FolderOpen, "folder_open"),
            (Icons.Sync, "arrow_sync"),
            (Icons.Download, "arrow_download"),
            (Icons.Folder, "folder"),
            (Icons.World, "earth"),
            (Icons.Photo, "image"),
            (Icons.Completed, "checkmark_circle"),
            (Icons.Info, "info"),
            (Icons.FitPage, "full_screen_maximize"),
            (Icons.Diagnostic, "pulse"),
            (Icons.ReportDocument, "document_text"),
            (Icons.ErrorBadge, "dismiss_circle"),
            (Icons.Puzzle, "puzzle_piece"),
            (Icons.Heart, "heart"),
            (Icons.HardDrive, "hard_drive"),
        ];
        Assert.Equal(35, icons.Select(icon => icon.Glyph).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(icons.Select(icon => icon.Glyph).Order(StringComparer.Ordinal),
            typeof(Icons).GetFields().Select(field => (string)field.GetRawConstantValue()!).Order(StringComparer.Ordinal));
        foreach (var (glyph, stem) in icons)
        {
            uint scalar = (uint)Assert.Single(glyph.EnumerateRunes().ToArray()).Value;
            Assert.Equal(map.RootElement.GetProperty($"ic_fluent_{stem}_24_regular").GetUInt32(), scalar);
            Assert.NotEqual(0, face.GetGlyph(scalar));
        }
    });

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public Task Glyphs_leave_ink_at_each_requested_size(bool dark, int scale) => fixture.Dispatch(() =>
    {
        var app = Application.Current!;
        var variant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        Assert.True(app.TryFindResource("IconFont", variant, out object? resource));
        var face = new Typeface(Assert.IsType<FontFamily>(resource));
        Assert.True(app.TryFindResource("TextFillColorPrimaryBrush", variant, out object? foreground));
        Assert.True(app.TryFindResource("SolidBackgroundFillColorBaseBrush", variant, out object? background));
        var ink = Assert.IsAssignableFrom<IBrush>(foreground);
        var paper = Assert.IsAssignableFrom<IBrush>(background);
        string[] glyphs = [.. typeof(Icons).GetFields().Select(field => (string)field.GetRawConstantValue()!)];

        const int size = 52, columns = 14, rows = 10;
        var dpi = new Vector(96 * scale, 96 * scale);
        using var sheet = new RenderTargetBitmap(new PixelSize(columns * size * scale, rows * size * scale), dpi);
        using (DrawingContext layout = sheet.CreateDrawingContext())
        {
            layout.DrawRectangle(paper, null, new Rect(0, 0, columns * size, rows * size));
            int item = 0;
            foreach (int fontSize in new[] { 13, 16, 22, 44 })
            foreach (string glyph in glyphs)
            {
                using var tile = new RenderTargetBitmap(new PixelSize(size * scale, size * scale), dpi);
                var text = new FormattedText(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, fontSize, ink);
                var centered = new Point((size - text.Width) / 2, (size - text.Height) / 2);
                using (DrawingContext drawing = tile.CreateDrawingContext())
                {
                    drawing.DrawRectangle(paper, null, new Rect(0, 0, size, size));
                    drawing.DrawText(text, centered);
                }

                using var buffer = new WriteableBitmap(tile.PixelSize, dpi, PixelFormat.Bgra8888, AlphaFormat.Premul);
                using (ILockedFramebuffer frame = buffer.Lock())
                {
                    tile.CopyPixels(frame, AlphaFormat.Premul);
                    var bytes = new byte[frame.RowBytes * frame.Size.Height];
                    Marshal.Copy(frame.Address, bytes, 0, bytes.Length);
                    byte bgB = bytes[0], bgG = bytes[1], bgR = bytes[2];
                    Assert.Contains(Enumerable.Range(0, frame.Size.Height), y =>
                        Enumerable.Range(0, frame.Size.Width).Any(x =>
                        {
                            int p = y * frame.RowBytes + x * 4;
                            return Math.Abs(bytes[p] - bgB) > 8 || Math.Abs(bytes[p + 1] - bgG) > 8 || Math.Abs(bytes[p + 2] - bgR) > 8;
                        }));
                }
                layout.DrawText(text, new Point(item % columns * size + centered.X, item / columns * size + centered.Y));
                item++;
            }
        }
        if (Environment.GetEnvironmentVariable("ORTHOSTREAMXP_ICON_SHEETS") is { } directory)
            sheet.Save(Path.Join(directory, $"icons-{variant}-{scale}x.png"));
    });
}
