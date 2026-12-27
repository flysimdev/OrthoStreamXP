using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.GestureRecognizers;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace OrthoStreamXP.Gui;

/// <summary>The Cache map's fixed-size layers, sharing the same fit, pan and zoom viewport.</summary>
internal sealed class ZoomPanel : Grid
{
    public static readonly StyledProperty<double> ContentWidthProperty = AvaloniaProperty.Register<ZoomPanel, double>(nameof(ContentWidth));
    public static readonly StyledProperty<double> ContentHeightProperty = AvaloniaProperty.Register<ZoomPanel, double>(nameof(ContentHeight));
    public static readonly StyledProperty<double> MaxScaleProperty = AvaloniaProperty.Register<ZoomPanel, double>(nameof(MaxScale), 4,
        validate: value => double.IsFinite(value) && value > 0);
    public static readonly StyledProperty<double> MinViewHeightProperty = AvaloniaProperty.Register<ZoomPanel, double>(nameof(MinViewHeight), 300);
    public static readonly StyledProperty<double> MaxViewHeightProperty = AvaloniaProperty.Register<ZoomPanel, double>(nameof(MaxViewHeight), 520);
    public static readonly StyledProperty<double> ScaleProperty = AvaloniaProperty.Register<ZoomPanel, double>(nameof(Scale), 1);

    private const double ButtonStep = 1.6;
    private static readonly Cursor PanCursor = new(StandardCursorType.SizeAll);
    private IPointer? _pointer;
    private Cursor? _originalCursor;
    private Point _last;
    private bool _dragging;
    private double _pinchScale = 1;
    private bool _pinching;
    private Window? _window;

    static ZoomPanel()
    {
        AffectsMeasure<ZoomPanel>(ContentWidthProperty, ContentHeightProperty, MinViewHeightProperty, MaxViewHeightProperty);
        AffectsArrange<ZoomPanel>(MaxScaleProperty);
    }

    public ZoomPanel()
    {
        ClipToBounds = true;
        SetCurrentValue(BackgroundProperty, Brushes.Transparent);
        ZoomIn = new RelayCommand(() => ZoomBy(ButtonStep), () => Viewport.CanZoomIn);
        ZoomOut = new RelayCommand(() => ZoomBy(1 / ButtonStep), () => Viewport.CanZoomOut);
        ShowAll = new RelayCommand(() =>
        {
            var before = ViewState;
            Viewport.Fit();
            Publish(before);
        }, () => !Viewport.IsFitted);
        AddHandler(PointerPressedEvent, OnPress, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnMove, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnRelease, RoutingStrategies.Tunnel, handledEventsToo: true);
        GestureRecognizers.Add(new PinchGestureRecognizer());
        AddHandler(Gestures.PinchEvent, OnPinch);
        AddHandler(Gestures.PinchEndedEvent, OnPinchEnded);
        AddHandler(Gestures.PointerTouchPadGestureMagnifyEvent, OnMagnify);
    }

    public event EventHandler? ViewChanged;
    public MapViewport Viewport { get; } = new();
    public ICommand ZoomIn { get; }
    public ICommand ZoomOut { get; }
    public ICommand ShowAll { get; }

    public double ContentWidth { get => GetValue(ContentWidthProperty); set => SetValue(ContentWidthProperty, value); }
    public double ContentHeight { get => GetValue(ContentHeightProperty); set => SetValue(ContentHeightProperty, value); }
    public double MaxScale { get => GetValue(MaxScaleProperty); set => SetValue(MaxScaleProperty, value); }
    public double MinViewHeight { get => GetValue(MinViewHeightProperty); set => SetValue(MinViewHeightProperty, value); }
    public double MaxViewHeight { get => GetValue(MaxViewHeightProperty); set => SetValue(MaxViewHeightProperty, value); }
    public double Scale { get => GetValue(ScaleProperty); set => SetValue(ScaleProperty, value); }

    private (double Scale, double X, double Y, Size View, Size Content, bool Fitted, double Maximum) ViewState =>
        (Viewport.Scale, Viewport.OffsetX, Viewport.OffsetY, Viewport.View, Viewport.Content, Viewport.IsFitted, Viewport.MaxScale);

    protected override Size MeasureOverride(Size constraint)
    {
        double width = double.IsFinite(constraint.Width) ? constraint.Width : ContentWidth;
        double height = ContentWidth > 0 ? width * ContentHeight / ContentWidth : MinViewHeight;
        height = Math.Clamp(height, MinViewHeight, Math.Max(MinViewHeight, MaxViewHeight));
        if (double.IsFinite(constraint.Height)) height = Math.Min(height, constraint.Height);
        var size = new Size(width, height);
        base.MeasureOverride(size);
        return size;
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        var before = ViewState;
        if (Viewport.MaxScale != MaxScale) Viewport.MaxScale = MaxScale;
        Viewport.Resize(arrangeSize, new Size(ContentWidth, ContentHeight));
        Publish(before);
        return base.ArrangeOverride(arrangeSize);
    }

    private void Publish((double Scale, double X, double Y, Size View, Size Content, bool Fitted, double Maximum) before)
    {
        if (Scale != Viewport.Scale) SetCurrentValue(ScaleProperty, Viewport.Scale);
        var after = ViewState;
        if (before == after) return;
        if (before with { Maximum = after.Maximum } != after)
            ViewChanged?.Invoke(this, EventArgs.Empty);
        RelayCommand.Refresh();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (ZoomAt(e.GetPosition(this), MapInput.WheelFactor(e.Delta.Y))) e.Handled = true;
    }

    private void OnMagnify(object? sender, PointerDeltaEventArgs e)
    {
        if (_pinching || MapInput.MagnifyFactor(e.Delta.Y) is 1) return;
        CancelDrag();
        e.Handled = ZoomAt(e.GetPosition(this), MapInput.MagnifyFactor(e.Delta.Y));
    }

    private void OnPinch(object? sender, PinchEventArgs e)
    {
        CancelDrag();
        _pinching = true;
        e.Handled = ZoomAt(e.ScaleOrigin, MapInput.PinchFactor(e.Scale, ref _pinchScale));
    }

    private void OnPinchEnded(object? sender, PinchEndedEventArgs e) => ResetPinch();

    private void ResetPinch()
    {
        _pinchScale = 1;
        _pinching = false;
    }

    private void OnPress(object? sender, PointerPressedEventArgs e)
    {
        if (_pointer is not null || _pinching || e.Pointer.Type == PointerType.Touch) return;
        PointerPoint point = e.GetCurrentPoint(this);
        if (point.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
            !MapInput.HoldsOnly(point.Properties, MouseButton.Left)) return;
        _pointer = e.Pointer;
        _last = point.Position;
    }

    private void OnMove(object? sender, PointerEventArgs e)
    {
        if (_pointer != e.Pointer) return;
        if (_dragging && e.Pointer.Captured != this)
        {
            CancelDrag();
            return;
        }
        PointerPoint point = e.GetCurrentPoint(this);
        if (!MapInput.HoldsOnly(point.Properties, MouseButton.Left))
        {
            e.Handled |= _dragging;
            CancelDrag();
            return;
        }
        Vector delta = point.Position - _last;
        if (!_dragging)
        {
            if (!MapInput.PastTap(this, e.Pointer, delta)) return;
            _originalCursor = Cursor;
            _dragging = true;
            e.Pointer.Capture(this);
            if (e.Pointer.Captured != this)
            {
                CancelDrag();
                return;
            }
            SetCurrentValue(CursorProperty, PanCursor);
        }
        var before = ViewState;
        Viewport.PanBy(delta);
        _last = point.Position;
        Publish(before);
        e.Handled = true;
    }

    private void OnRelease(object? sender, PointerReleasedEventArgs e)
    {
        if (_pointer != e.Pointer || e.InitialPressMouseButton != MouseButton.Left) return;
        e.Handled |= _dragging && e.Pointer.Captured == this;
        CancelDrag();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_pointer == e.Pointer && (e.Source == this || e.Pointer.Captured is null)) CancelDrag();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsEffectivelyEnabledProperty && !IsEffectivelyEnabled) CancelDrag();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = e.Root as Window;
        if (_window is not null) _window.Deactivated += OnDeactivated;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_window is not null) _window.Deactivated -= OnDeactivated;
        _window = null;
        CancelDrag();
        ResetPinch();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        CancelDrag();
        ResetPinch();
    }

    private void CancelDrag()
    {
        IPointer? pointer = _pointer;
        _pointer = null;
        if (!_dragging) return;
        _dragging = false;
        SetCurrentValue(CursorProperty, _originalCursor);
        _originalCursor = null;
        if (pointer?.Captured == this) pointer.Capture(null);
    }

    private void ZoomBy(double factor) => ZoomAt(new Point(Bounds.Width / 2, Bounds.Height / 2), factor);

    private bool ZoomAt(Point at, double factor)
    {
        var before = ViewState;
        if (!Viewport.ZoomAt(at, factor)) return false;
        Publish(before);
        return true;
    }
}
