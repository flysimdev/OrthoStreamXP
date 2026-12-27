using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace OrthoStreamXP.Gui;

/// <summary>Owns one snapshot of the dragged row, positioned above the page in its adorner layer.</summary>
internal sealed class DragGhost : IDisposable
{
    private readonly Control _page;
    private readonly AdornerLayer _layer;
    private readonly Image _image;
    private RenderTargetBitmap? _snapshot;

    private DragGhost(Control page, AdornerLayer layer, Image image, RenderTargetBitmap snapshot)
    {
        _page = page;
        _layer = layer;
        _image = image;
        _snapshot = snapshot;
    }

    internal RenderTargetBitmap? Snapshot => _snapshot;

    public static DragGhost? TryCreate(Control page, Control row) =>
        TryCreate(page, row, TopLevel.GetTopLevel(row)?.RenderScaling ?? 1);

    internal static DragGhost? TryCreate(Control page, Control row, double scale)
    {
        Size size = row.Bounds.Size;
        if (!MapDrawing.HasArea(size) || !double.IsFinite(scale) || scale <= 0 ||
            AdornerLayer.GetAdornerLayer(page) is not { } layer ||
            row.TranslatePoint(default, page) is not { } rowOnPage ||
            page.TranslatePoint(rowOnPage, layer) is not { } start) return null;

        double width = Math.Ceiling(size.Width * scale), height = Math.Ceiling(size.Height * scale);
        if (width > int.MaxValue || height > int.MaxValue) return null;
        var snapshot = new RenderTargetBitmap(new PixelSize(Math.Max(1, checked((int)width)), Math.Max(1, checked((int)height))),
            new Vector(96 * scale, 96 * scale));
        var image = new Image
        {
            Width = size.Width, Height = size.Height, Stretch = Stretch.Fill, IsHitTestVisible = false, Opacity = 0.92,
            Effect = new DropShadowEffect { BlurRadius = 18, OffsetX = 0, OffsetY = 4, Color = Colors.Black, Opacity = 0.35 },
        };
        try
        {
            snapshot.Render(row);
            image.Source = new SnapshotImage(snapshot, size, scale);
            Canvas.SetLeft(image, start.X);
            Canvas.SetTop(image, start.Y);
            layer.Children.Add(image);
            return new DragGhost(page, layer, image, snapshot);
        }
        catch
        {
            layer.Children.Remove(image);
            image.Source = null;
            snapshot.Dispose();
            throw;
        }
    }

    public void MoveTo(Point topLeft)
    {
        if (_snapshot is null || _page.TranslatePoint(topLeft, _layer) is not { } at) return;
        Canvas.SetLeft(_image, at.X);
        Canvas.SetTop(_image, at.Y);
    }

    public void Dispose()
    {
        if (_snapshot is not { } snapshot) return;
        _snapshot = null;
        _layer.Children.Remove(_image);
        _image.Source = null;
        snapshot.Dispose();
    }

    // Image supplies a source rectangle in DIPs. A render-target bitmap samples in physical pixels.
    private sealed class SnapshotImage(RenderTargetBitmap bitmap, Size size, double scaling) : IImage
    {
        public Size Size => size;

        public void Draw(DrawingContext context, Rect sourceRect, Rect destRect) =>
            context.DrawImage(bitmap, new Rect(sourceRect.Position * scaling, sourceRect.Size * scaling), destRect);
    }
}
