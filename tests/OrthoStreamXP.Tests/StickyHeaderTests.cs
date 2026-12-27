using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using OrthoStreamXP.Gui;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class StickyHeaderTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Pinning_tracks_the_section_and_its_theme_without_changing_layout(bool dark) => fixture.Dispatch(() =>
    {
        var original = new TranslateTransform(1, 0);
        var layer = new Border { Name = "PreviewPinLayer", Width = 160, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        var header = new Border { Name = "PreviewPin", Height = 60, Child = layer, ZIndex = 3, RenderTransform = original };
        var detail = new Border { Height = 240 };
        var section = new StackPanel { Children = { header, detail } };
        var preceding = new Border { Height = 120 };
        var content = new StackPanel { Children = { preceding, section, new Border { Height = 600 } } };
        var viewer = new ScrollViewer { Content = content };
        viewer.Styles.Add(PinnedStyle("PreviewPin", "SolidBackgroundFillColorBaseBrush"));
        viewer.Styles.Add(PinnedStyle("PreviewPinLayer", "LayerFillColorDefaultBrush"));
        var window = ControlRendering.Show(viewer, dark, 450, 280);
        var states = new List<bool>();
        using var sticky = new StickyHeader(viewer, header, pinned =>
        {
            states.Add(pinned);
            header.Classes.Set("pinned", pinned);
            layer.Classes.Set("pinned", pinned);
        });
        try
        {
            Rect detailLayout = detail.Bounds;
            Scroll(100);
            Assert.Equal(0, Shift());
            Scroll(120);
            Assert.Equal(0, Shift());
            Scroll(170);
            Assert.Equal(50, Shift());
            Assert.Equal(new[] { true }, states);
            Assert.Equal(1, header.ZIndex);
            Assert.Equal(0, header.TranslatePoint(default, viewer)!.Value.Y, 8);
            Assert.Equal(detailLayout, detail.Bounds);
            for (int i = 0; i < 3; i++) Refresh();
            Assert.Equal(50, Shift());

            Assert.True(header.TryFindResource("SolidBackgroundFillColorBaseBrush", header.ActualThemeVariant, out object? solid));
            Assert.True(layer.TryFindResource("LayerFillColorDefaultBrush", layer.ActualThemeVariant, out object? overlay));
            Assert.Same(solid, header.Background);
            Assert.Same(overlay, layer.Background);
            using var frame = ControlRendering.Render(viewer, 2);
            var pin = frame.GetPixel(400, 20);
            Assert.Equal((byte)255, pin.Alpha);
            window.RequestedThemeVariant = dark ? ThemeVariant.Light : ThemeVariant.Dark;
            Refresh();
            Assert.NotSame(solid, header.Background);
            Assert.NotSame(overlay, layer.Background);
            using var changed = ControlRendering.Render(viewer, 2);
            Assert.NotEqual(pin, changed.GetPixel(400, 20));

            Scroll(380);
            Assert.Equal(240, Shift());
            Assert.Equal(-20, header.TranslatePoint(default, viewer)!.Value.Y, 8);
            preceding.Height = 140;
            Refresh();
            Assert.Equal(240, Shift());
            header.Height = 75;
            Refresh();
            Assert.Equal(240, Shift());
            section.IsVisible = false;
            Refresh();
            Assert.Equal(0, Shift());
            section.IsVisible = true;
            Refresh();
            Scroll(170);
            Assert.Equal(30, Shift());
            Scroll(0);
            Assert.Equal(0, Shift());
            Assert.Null(header.Background);
            Assert.Null(layer.Background);
            Assert.Equal(new[] { true, false, true, false }, states);
            Scroll(220);
            sticky.Dispose();
            Assert.Same(original, header.RenderTransform);
            Assert.Equal(3, header.ZIndex);
            Assert.Equal(new[] { true, false, true, false, true, false }, states);
        }
        finally
        {
            window.Close();
        }

        double Shift() => Assert.IsType<TranslateTransform>(header.RenderTransform).Y;

        void Scroll(double y)
        {
            viewer.Offset = new Vector(0, y);
            Refresh();
        }

        void Refresh()
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
    });

    private static Style PinnedStyle(string name, string key) => new(selector => selector.OfType<Border>().Name(name).Class("pinned"))
    {
        Setters = { new Setter(Border.BackgroundProperty, new DynamicResourceExtension(key)) },
    };
}
