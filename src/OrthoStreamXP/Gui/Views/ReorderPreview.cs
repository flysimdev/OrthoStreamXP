using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace OrthoStreamXP.Gui;

/// <summary>Slides the realized rows into their proposed slots while hit testing uses their original layout.</summary>
internal sealed class ReorderPreview
{
    internal static readonly TimeSpan SlideDuration = TimeSpan.FromMilliseconds(160);
    private const double PlaceholderOpacity = 0.25;
    private readonly Row[] _rows;
    private readonly int _from;
    private int? _insertAt;
    private IDisposable? _restore;
    private bool _resetting, _restored;

    internal StackPanel Panel { get; }

    public ReorderPreview(ItemsControl list, int from)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(from);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(from, list.Items.Count);
        _from = from;
        _rows = new Row[list.Items.Count];
        if (list.ContainerFromIndex(0)?.GetVisualParent() is not StackPanel { Orientation: Avalonia.Layout.Orientation.Vertical, Spacing: 0 } panel)
            throw new InvalidOperationException("Scenery reorder requires a realized, nonvirtualized vertical stack.");
        Panel = panel;
        for (int i = 0; i < _rows.Length; i++)
        {
            Control? container = list.ContainerFromIndex(i);
            if (container is null || container.GetVisualParent() != Panel || container.Margin != default ||
                !MapDrawing.HasArea(container.Bounds.Size) || !ReferenceEquals(list.ItemFromContainer(container), list.Items[i]))
                throw new InvalidOperationException("The realized scenery rows do not match the list.");
            _rows[i] = new Row(container, list.Items[i]);
        }

        try
        {
            foreach (Row row in _rows) row.Install();
            _rows[_from].Control.SetCurrentValue(Visual.OpacityProperty, PlaceholderOpacity);
            Panel.DetachedFromVisualTree += OnDetached;
        }
        catch
        {
            Reset(animate: false);
            throw;
        }
    }

    internal bool IsValid(ItemsControl list)
    {
        if (_restored || !Panel.IsEffectivelyVisible || _rows.Length != list.Items.Count) return false;
        for (int i = 0; i < _rows.Length; i++)
        {
            Row row = _rows[i];
            if (!ReferenceEquals(list.Items[i], row.Item) || list.ContainerFromIndex(i) != row.Control ||
                row.Control.GetVisualParent() != Panel || row.Control.Bounds != row.Slot) return false;
        }
        return true;
    }

    public int InsertIndex(Point panelPoint)
    {
        for (int i = 0; i < _rows.Length; i++)
            if (panelPoint.Y < _rows[i].Slot.Y + _rows[i].Slot.Height / 2) return i;
        return _rows.Length;
    }

    public void Show(int? insertAt)
    {
        if (_resetting || _restored || insertAt == _insertAt) return;
        if (insertAt is < 0 || insertAt > _rows.Length) throw new ArgumentOutOfRangeException(nameof(insertAt));
        _insertAt = insertAt;
        int destination = insertAt is not { } gap ? _from : gap > _from ? gap - 1 : gap;
        double height = _rows[_from].Slot.Height, sourceOffset = 0;
        for (int i = 0; i < _rows.Length; i++)
        {
            if (i == _from) continue;
            double offset = destination > _from && i > _from && i <= destination ? -height
                : destination < _from && i >= destination && i < _from ? height : 0;
            sourceOffset -= Math.Sign(offset) * _rows[i].Slot.Height;
            _rows[i].Move(offset);
        }
        _rows[_from].Move(sourceOffset);
    }

    public void Reset(bool animate)
    {
        if (_restored) return;
        _rows[_from].RestoreOpacity();
        if (!animate || !Panel.IsAttachedToVisualTree())
        {
            Restore();
            return;
        }
        if (_resetting) return;
        _resetting = true;
        bool moved = false;
        foreach (Row row in _rows)
        {
            moved |= row.Target != 0 || row.Offset.Y != 0;
            row.Move(0);
        }
        if (moved) _restore = DispatcherTimer.RunOnce(Restore, SlideDuration);
        else Restore();
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e) => Reset(animate: false);

    private void Restore()
    {
        if (_restored) return;
        _restored = true;
        _restore?.Dispose();
        _restore = null;
        Panel.DetachedFromVisualTree -= OnDetached;
        foreach (Row row in _rows) row.Restore();
    }

    private sealed class Row
    {
        private readonly ITransform? _originalTransform;
        private readonly RelativePoint _originalOrigin;
        private readonly double _originalOpacity;
        private bool _installed;

        internal Row(Control control, object? item)
        {
            Control = control;
            Item = item;
            Slot = control.Bounds;
            _originalTransform = control.RenderTransform;
            _originalOrigin = control.RenderTransformOrigin;
            _originalOpacity = control.Opacity;
            Offset = new TranslateTransform
            {
                Transitions =
                [
                    new DoubleTransition { Property = TranslateTransform.YProperty, Duration = SlideDuration, Easing = new CubicEaseOut() },
                ],
            };
        }

        internal Control Control { get; }
        internal object? Item { get; }
        internal Rect Slot { get; }
        internal TranslateTransform Offset { get; }
        internal double Target { get; private set; }

        internal void Install()
        {
            _installed = true;
            Control.SetCurrentValue(Visual.RenderTransformOriginProperty, RelativePoint.TopLeft);
            Control.SetCurrentValue(Visual.RenderTransformProperty, Offset);
        }

        internal void Move(double target)
        {
            if (Target == target) return;
            Target = target;
            Offset.Y = target;
        }

        internal void RestoreOpacity()
        {
            if (_installed) Control.SetCurrentValue(Visual.OpacityProperty, _originalOpacity);
        }

        internal void Restore()
        {
            if (!_installed) return;
            _installed = false;
            Offset.Transitions = null;
            Offset.Y = 0;
            Control.SetCurrentValue(Visual.RenderTransformProperty, _originalTransform);
            Control.SetCurrentValue(Visual.RenderTransformOriginProperty, _originalOrigin);
        }
    }
}
