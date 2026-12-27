using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.GestureRecognizers;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using OrthoGlobalXP.Airports;
using OrthoGlobalXP.Geo;
using GlobalCity = OrthoGlobalXP.Regions.City;

namespace OrthoStreamXP.Gui;

/// <summary>Build Scenery's Web Mercator view of available, selected and built one-degree tiles.</summary>
internal sealed class TileMapView : Control
{
    public static readonly StyledProperty<TileMapModel?> ModelProperty = AvaloniaProperty.Register<TileMapView, TileMapModel?>(nameof(Model));
    public static readonly StyledProperty<bool> ShowStreetMapProperty = AvaloniaProperty.Register<TileMapView, bool>(nameof(ShowStreetMap));
    public static readonly StyledProperty<bool> ShowCitiesProperty = AvaloniaProperty.Register<TileMapView, bool>(nameof(ShowCities), true);
    public static readonly StyledProperty<IReadOnlyList<Runway>?> RunwaysProperty =
        AvaloniaProperty.Register<TileMapView, IReadOnlyList<Runway>?>(nameof(Runways));
    public static readonly StyledProperty<AirportZoomPreview?> AirportPreviewProperty =
        AvaloniaProperty.Register<TileMapView, AirportZoomPreview?>(nameof(AirportPreview));
    public static readonly StyledProperty<IReadOnlyList<GlobalCity>?> CitiesProperty =
        AvaloniaProperty.Register<TileMapView, IReadOnlyList<GlobalCity>?>(nameof(Cities));
    public static readonly StyledProperty<IBrush> BackgroundProperty = 
        AvaloniaProperty.Register<TileMapView, IBrush>(nameof(Background), Solid(Color.FromRgb(0x20, 0x20, 0x20)));
    public static readonly StyledProperty<IBrush> ForegroundProperty = 
        AvaloniaProperty.Register<TileMapView, IBrush>(nameof(Foreground), Solid(Colors.White));
    public static readonly StyledProperty<IBrush> PickedBrushProperty = 
        AvaloniaProperty.Register<TileMapView, IBrush>(nameof(PickedBrush), Solid(Color.FromRgb(0x3D, 0x8B, 0xFD)));
    public static readonly StyledProperty<IBrush> BuiltBrushProperty = 
        AvaloniaProperty.Register<TileMapView, IBrush>(nameof(BuiltBrush), Solid(Color.FromRgb(0x2F, 0xA3, 0x6B)));
    public static readonly StyledProperty<IBrush> BuildingBrushProperty = 
        AvaloniaProperty.Register<TileMapView, IBrush>(nameof(BuildingBrush), Solid(Color.FromRgb(0xF0, 0xA0, 0x30)));
    public static readonly StyledProperty<IBrush> FailedBrushProperty = 
        AvaloniaProperty.Register<TileMapView, IBrush>(nameof(FailedBrush), Solid(Color.FromRgb(0xE0, 0x52, 0x52)));

    internal const double MaxLatitude = 85.0511287798;
    private const double ClickSlop = 4, CityZoomBias = 1;
    private const int MaxCityOccupancy = 400;
    private const double MinScale = 540, MaxScale = 256.0 * (1 << 16);
    private const double GridFrom = 6, LabelsFrom = 56, FinerTexturesFrom = 40, RunwaysFrom = 90;
    private const int PreviewTilesPerFrame = 64;

    private static readonly IPen RunwayPen = new Pen(Brushes.White, 2.5) { LineCap = PenLineCap.Round }.ToImmutable();
    private static readonly IPen RunwayCasing = new Pen(Solid(Color.FromRgb(0x20, 0x20, 0x20)), 4.5) { LineCap = PenLineCap.Round }.ToImmutable();
    private static readonly Cursor PanCursor = new(StandardCursorType.SizeAll);
    private static readonly Color StreetInk = Color.FromRgb(0x1A, 0x22, 0x2C);
    private static readonly IBrush StreetCityText = Solid(StreetInk);
    private static readonly IPen StreetCityHalo = new Pen(Solid(Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF)), 3)
        { LineJoin = PenLineJoin.Round, LineCap = PenLineCap.Round }.ToImmutable();
    private static readonly IBrush[] FinerFills =
        [Solid(Color.FromRgb(0xFF, 0xC8, 0x2E)), Solid(Color.FromRgb(0xE8, 0x4F, 0xD8)), Solid(Color.FromRgb(0xFF, 0x40, 0x40))];

    private readonly List<Run>[] _rows = [.. Enumerable.Range(0, 180).Select(_ => new List<Run>())];
    private readonly List<Edge> _sceneryEdges = [];
    private readonly Dictionary<TileCoordinate, IReadOnlyList<FinerTexture>> _preview = [];
    private readonly Dictionary<TileCoordinate, List<Runway>> _runwaysByTile = [];
    private readonly Dictionary<GlobalCity, Geometry?> _cityLabels = [];
    private readonly Func<IStreetMapTiles> _streetMapFactory;
    private IStreetMapTiles? _streetMap;
    private RenderTargetBitmap? _airportBitmap;
    private (Size Size, double Scale, double X, double Y, double Dpi) _airportBitmapView;
    private bool _airportComplete, _streetMapStopped;
    private Palette? _palette;
    private (Color Background, Color Ink, Color Picked, Color Built, Color Building, Color Failed) _paletteColors;

    private TopLevel? _root;
    private TileMapModel? _subscribedModel;
    private int _attachment;
    private bool _redrawQueued;

    private double _centerX = 0.5, _centerY = 0.5, _scale;
    private FrameRequest? _pendingFrame;
    private IPointer? _pointer;
    private Point _pressedAt, _lastMouse;
    private Point? _hoverAt;
    private MouseButton _button;
    private DragMode _drag;
    private double _pinchScale = 1;
    private bool _moved, _pinching;

    static TileMapView() => AffectsRender<TileMapView>(ModelProperty, ShowStreetMapProperty, ShowCitiesProperty, RunwaysProperty,
        AirportPreviewProperty, CitiesProperty, BackgroundProperty, ForegroundProperty, PickedBrushProperty, BuiltBrushProperty,
        BuildingBrushProperty, FailedBrushProperty);

    public TileMapView() : this(static () => new StreetMapTiles()) { }

    internal TileMapView(Func<IStreetMapTiles> streetMapFactory)
    {
        _streetMapFactory = streetMapFactory;
        Focusable = true;
        ClipToBounds = true;
        GestureRecognizers.Add(new PinchGestureRecognizer());
        AddHandler(Gestures.PinchEvent, OnPinch);
        AddHandler(Gestures.PinchEndedEvent, OnPinchEnded);
        AddHandler(Gestures.PointerTouchPadGestureMagnifyEvent, OnMagnify);
    }

    private enum DragMode { Pan, Pick, Drop }

    private enum Shade { NoScenery, Land, Picked, Built, PickedBuilt, Building, Failed }

    public event EventHandler<TileCoordinate?>? HoverChanged;

    public TileMapModel? Model { get => GetValue(ModelProperty); set => SetValue(ModelProperty, value); }
    public bool ShowStreetMap { get => GetValue(ShowStreetMapProperty); set => SetValue(ShowStreetMapProperty, value); }
    public bool ShowCities { get => GetValue(ShowCitiesProperty); set => SetValue(ShowCitiesProperty, value); }
    public IReadOnlyList<Runway>? Runways { get => GetValue(RunwaysProperty); set => SetValue(RunwaysProperty, value); }
    public AirportZoomPreview? AirportPreview { get => GetValue(AirportPreviewProperty); set => SetValue(AirportPreviewProperty, value); }
    public IReadOnlyList<GlobalCity>? Cities { get => GetValue(CitiesProperty); set => SetValue(CitiesProperty, value); }
    public IBrush Background { get => GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }
    public IBrush Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public IBrush PickedBrush { get => GetValue(PickedBrushProperty); set => SetValue(PickedBrushProperty, value); }
    public IBrush BuiltBrush { get => GetValue(BuiltBrushProperty); set => SetValue(BuiltBrushProperty, value); }
    public IBrush BuildingBrush { get => GetValue(BuildingBrushProperty); set => SetValue(BuildingBrushProperty, value); }
    public IBrush FailedBrush { get => GetValue(FailedBrushProperty); set => SetValue(FailedBrushProperty, value); }

    internal double PixelsPerDegree => _scale / 360;

    private double Scaling => _root?.RenderScaling ?? 1;

    private Palette Colours
    {
        get
        {
            var colors = (ColorOf(Background), ColorOf(Foreground), ColorOf(PickedBrush), ColorOf(BuiltBrush),
                ColorOf(BuildingBrush), ColorOf(FailedBrush));
            if (_palette is not null && colors == _paletteColors) return _palette;
            _paletteColors = colors;
            _cityLabels.Clear();
            return _palette = new Palette(colors.Item1, colors.Item2, colors.Item3, colors.Item4, colors.Item5, colors.Item6);
        }
    }

    public void CenterOn(double lat, double lon, double? pixelsPerDegree = null)
    {
        if (!double.IsFinite(lat) || !double.IsFinite(lon)) return;
        _pendingFrame = null;
        Initialize(Bounds.Size);
        _centerX = Math.Clamp(WorldX(lon), 0, 1);
        _centerY = Math.Clamp(WorldY(lat), 0, 1);
        if (pixelsPerDegree is { } ppd && double.IsFinite(ppd)) _scale = Math.Clamp(ppd * 360, MinScale, MaxScale);
        ViewChanged();
    }

    public void Frame(double west, double south, double east, double north, double maxPixelsPerDegree = MaxScale / 360)
    {
        if (!double.IsFinite(west) || !double.IsFinite(south) || !double.IsFinite(east) || !double.IsFinite(north) ||
            !double.IsFinite(maxPixelsPerDegree)) return;
        _pendingFrame = new FrameRequest(west, south, east, north, maxPixelsPerDegree);
        Initialize(Bounds.Size);
        ViewChanged();
    }

    public void ZoomBy(double factor) => ZoomAt(new Point(Bounds.Width / 2, Bounds.Height / 2), factor);

    private void Initialize(Size size)
    {
        if (!MapDrawing.HasArea(size)) return;
        if (_scale <= 0) _scale = Math.Clamp(Math.Min(size.Width, size.Height), MinScale, MaxScale);
        if (_pendingFrame is not { } frame) return;
        _pendingFrame = null;
        double x0 = WorldX(frame.West), x1 = WorldX(frame.East), y0 = WorldY(frame.North), y1 = WorldY(frame.South);
        _centerX = Math.Clamp((x0 + x1) / 2, 0, 1);
        _centerY = Math.Clamp((y0 + y1) / 2, 0, 1);
        double fit = 0.85 * Math.Min(Math.Max(size.Width, 100) / Math.Max(x1 - x0, 1e-9),
            Math.Max(size.Height, 100) / Math.Max(y1 - y0, 1e-9));
        _scale = Math.Clamp(Math.Min(fit, frame.Maximum * 360), MinScale, MaxScale);
    }

    private void ViewChanged()
    {
        InvalidateVisual();
        if (_hoverAt is { } at) PublishHover(at);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var rect = new Rect(Bounds.Size);
        if (!MapDrawing.HasArea(rect.Size)) return;
        Initialize(rect.Size);
        Palette colours = Colours;
        context.DrawRectangle(colours.Outside, null, rect);
        using var clip = context.PushClip(rect);
        var world = new Rect(ToScreen(-180, MaxLatitude), ToScreen(180, -MaxLatitude));
        if (ShowStreetMap)
        {
            using (context.PushClip(world)) DrawStreetMap(context, rect.Width, rect.Height);
        }
        else context.DrawRectangle(colours.Ocean, null, world);

        DrawTiles(context, rect.Width, rect.Height);
        DrawGrid(context, rect.Width, rect.Height);
        DrawSceneryEdges(context, rect.Width, rect.Height);
        if (PixelsPerDegree >= FinerTexturesFrom) DrawAirports(context, rect.Width, rect.Height);
        else ReleaseAirportBitmap();
        if (PixelsPerDegree >= LabelsFrom) DrawLabels(context, rect.Width, rect.Height);
        if (ShowCities) DrawCities(context, rect.Width, rect.Height);
        if (_pointer is not null && _drag is DragMode.Pick or DragMode.Drop && _moved)
            context.DrawRectangle(colours.RectangleFill, colours.RectanglePen, new Rect(_pressedAt, _lastMouse).Normalize());
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_pointer is not null || _pinching) return;
        Initialize(Bounds.Size);
        if (_scale <= 0) return;
        PointerPoint p = e.GetCurrentPoint(this);
        MouseButton button = p.Properties.PointerUpdateKind switch
        {
            PointerUpdateKind.LeftButtonPressed => MouseButton.Left,
            PointerUpdateKind.RightButtonPressed => MouseButton.Right,
            PointerUpdateKind.MiddleButtonPressed => MouseButton.Middle,
            _ => MouseButton.None,
        };
        if (button == MouseButton.None || !MapInput.HoldsOnly(p.Properties, button)) return;
        Focus();
        _pointer = e.Pointer;
        _button = button;
        _drag = button == MouseButton.Left ? PrimaryMode(e.KeyModifiers, OperatingSystem.IsMacOS()) : DragMode.Pan;
        _pressedAt = _lastMouse = p.Position;
        _moved = button != MouseButton.Left;
        e.Pointer.Capture(this);
        if (e.Pointer.Captured != this)
        {
            CancelDrag();
            return;
        }
        if (_moved) SetCurrentValue(CursorProperty, PanCursor);
        // Leave touch presses available to the pinch recognizer, which takes capture with two contacts.
        e.Handled = e.Pointer.Type != PointerType.Touch;
    }

    private static DragMode PrimaryMode(KeyModifiers modifiers, bool macOs)
    {
        if (modifiers.HasFlag(KeyModifiers.Shift)) return DragMode.Pick;
        return modifiers.HasFlag(KeyModifiers.Control) || (macOs && modifiers.HasFlag(KeyModifiers.Meta)) ? DragMode.Drop : DragMode.Pan;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_pointer is not null && _pointer != e.Pointer) return;
        Initialize(Bounds.Size);
        PointerPoint point = e.GetCurrentPoint(this);
        if (_pointer != e.Pointer)
        {
            PublishHover(point.Position);
            return;
        }
        if (!MapInput.HoldsOnly(point.Properties, _button))
        {
            CancelDrag();
            PublishHover(point.Position);
            e.Handled = true;
            return;
        }
        if (!_moved && ((Vector)(point.Position - _pressedAt)).Length <= ClickSlop)
        {
            PublishHover(point.Position);
            return;
        }
        _moved = true;
        if (_drag == DragMode.Pan)
        {
            Vector delta = point.Position - _lastMouse;
            _centerX = Math.Clamp(_centerX - delta.X / _scale, 0, 1);
            _centerY = Math.Clamp(_centerY - delta.Y / _scale, 0, 1);
            if (Cursor != PanCursor) SetCurrentValue(CursorProperty, PanCursor);
        }
        _lastMouse = point.Position;
        InvalidateVisual();
        PublishHover(point.Position);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_pointer != e.Pointer || e.InitialPressMouseButton != _button) return;
        PointerPoint released = e.GetCurrentPoint(this);
        if (!MapInput.HoldsOnly(released.Properties, MouseButton.None))
        {
            CancelDrag();
            e.Handled = true;
            return;
        }
        Point at = released.Position;
        var model = Model;
        DragMode mode = _drag;
        Point start = _pressedAt;
        bool click = !_moved && ((Vector)(at - start)).Length <= ClickSlop && _button == MouseButton.Left;
        CancelDrag();
        if (mode is DragMode.Pick or DragMode.Drop) model?.Select(TilesIn(start, at), mode == DragMode.Pick);
        else if (click && TileAt(at) is { } tile) model?.Toggle(tile);
        PublishHover(at);
        e.Handled = true;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_pointer is null || _pointer == e.Pointer) PublishHover(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_pointer == e.Pointer && e.Source == this) CancelDrag();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && _pointer is not null)
        {
            CancelDrag();
            e.Handled = true;
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.Delta.Y == 0 || !double.IsFinite(e.Delta.Y)) return;
        Point at = e.GetPosition(this);
        ZoomAt(at, MapInput.WheelFactor(e.Delta.Y));
        PublishHover(at);
        e.Handled = true;
    }

    private void OnMagnify(object? sender, PointerDeltaEventArgs e)
    {
        double factor = MapInput.MagnifyFactor(e.Delta.Y);
        if (_pinching || factor == 1) return;
        CancelDrag();
        Point at = e.GetPosition(this);
        ZoomAt(at, factor);
        PublishHover(at);
        e.Handled = true;
    }

    private void OnPinch(object? sender, PinchEventArgs e)
    {
        CancelDrag();
        _pinching = true;
        ZoomAt(e.ScaleOrigin, MapInput.PinchFactor(e.Scale, ref _pinchScale));
        e.Handled = true;
    }

    private void OnPinchEnded(object? sender, PinchEndedEventArgs e) => ResetPinch();

    private void ResetPinch()
    {
        _pinching = false;
        _pinchScale = 1;
    }

    private void ZoomAt(Point at, double factor)
    {
        Initialize(Bounds.Size);
        if (_scale <= 0 || !double.IsFinite(factor) || factor <= 0) return;
        double next = Math.Clamp(_scale * factor, MinScale, MaxScale);
        if (next == _scale) return;
        double x = ScreenToWorldX(at.X), y = ScreenToWorldY(at.Y);
        _scale = next;
        _centerX = Math.Clamp(x - (at.X - Bounds.Width / 2) / next, 0, 1);
        _centerY = Math.Clamp(y - (at.Y - Bounds.Height / 2) / next, 0, 1);
        ViewChanged();
    }

    private void PublishHover(Point? at)
    {
        _hoverAt = at;
        HoverChanged?.Invoke(this, at is { } point ? TileAt(point) : null);
    }

    private void CancelDrag()
    {
        IPointer? pointer = _pointer;
        if (pointer is null) return;
        _pointer = null;
        _moved = false;
        if (Cursor == PanCursor) ClearValue(CursorProperty);
        if (pointer.Captured == this) pointer.Capture(null);
        InvalidateVisual();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ModelProperty)
        {
            CancelDrag();
            SubscribeModel();
            RebuildRows();
        }
        else if (change.Property == RunwaysProperty) IndexRunways();
        else if (change.Property == AirportPreviewProperty)
        {
            _preview.Clear();
            ReleaseAirportBitmap();
        }
        else if (change.Property == CitiesProperty) _cityLabels.Clear();
        else if (change.Property == ShowStreetMapProperty && !ShowStreetMap) _streetMap?.Want([]);
        else if (change.Property == IsEffectivelyEnabledProperty && !IsEffectivelyEnabled)
        {
            CancelDrag();
            ResetPinch();
        }
        else if (change.Property == BoundsProperty)
        {
            Initialize(Bounds.Size);
            ViewChanged();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Interlocked.Increment(ref _attachment);
        _root = e.Root as TopLevel;
        if (_root is not null) _root.ScalingChanged += OnScalingChanged;
        if (_root is Window window) window.Deactivated += OnDeactivated;
        _streetMapStopped = false;
        SubscribeModel();
        RebuildRows();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Interlocked.Increment(ref _attachment);
        if (_root is Window window) window.Deactivated -= OnDeactivated;
        if (_root is not null) _root.ScalingChanged -= OnScalingChanged;
        _root = null;
        SubscribeModel();
        CancelDrag();
        ResetPinch();
        PublishHover(null);
        StopStreetMap();
        ReleaseAirportBitmap();
        _redrawQueued = false;
        base.OnDetachedFromVisualTree(e);
    }

    internal void StopStreetMap()
    {
        _streetMapStopped = true;
        if (_streetMap is not { } tiles) return;
        _streetMap = null;
        tiles.TileLoaded -= OnStreetTileLoaded;
        UiWork.Observe(() => tiles.DisposeAsync().AsTask());
    }

    private void SubscribeModel()
    {
        if (_subscribedModel is not null) _subscribedModel.Changed -= OnTilesChanged;
        _subscribedModel = _root is null ? null : Model;
        if (_subscribedModel is not null) _subscribedModel.Changed += OnTilesChanged;
    }

    private void OnScalingChanged(object? sender, EventArgs e)
    {
        _cityLabels.Clear();
        ReleaseAirportBitmap();
        InvalidateVisual();
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        CancelDrag();
        ResetPinch();
    }

    private void IndexRunways()
    {
        _runwaysByTile.Clear();
        if (Runways is not { } runways) return;
        foreach (Runway runway in runways)
        {
            double lat = (runway.Lat1 + runway.Lat2) / 2, lon = (runway.Lon1 + runway.Lon2) / 2;
            if (!(lat is >= -90 and < 90 && lon is >= -180 and < 180)) continue;
            var tile = new TileCoordinate((int)Math.Floor(lat), (int)Math.Floor(lon));
            if (!_runwaysByTile.TryGetValue(tile, out List<Runway>? list)) _runwaysByTile[tile] = list = [];
            list.Add(runway);
        }
    }

    private void OnTilesChanged(object? sender, EventArgs e)
    {
        int generation = Volatile.Read(ref _attachment);
        if (Dispatcher.UIThread.CheckAccess()) Apply();
        else Dispatcher.UIThread.Post(Apply);

        void Apply()
        {
            if (generation == _attachment && _subscribedModel is not null && ReferenceEquals(sender, _subscribedModel))
                RebuildRows();
        }
    }

    private void OnStreetTileLoaded(object? sender, EventArgs e)
    {
        if (ShowStreetMap && ReferenceEquals(sender, _streetMap)) QueueRedraw();
    }

    private void QueueRedraw()
    {
        if (_redrawQueued || _root is null) return;
        _redrawQueued = true;
        int generation = _attachment;
        Dispatcher.UIThread.Post(() =>
        {
            if (generation != _attachment) return;
            _redrawQueued = false;
            InvalidateVisual();
        }, DispatcherPriority.Background);
    }

    private readonly record struct FrameRequest(double West, double South, double East, double North, double Maximum);

    /// <summary>Each row of tiles as runs of one shade, so a frame draws a few rectangles per row.</summary>
    private void RebuildRows()
    {
        TileMapModel? model = Model;
        for (int lat = -90; lat < 90; lat++)
        {
            List<Run> row = _rows[lat + 90];
            row.Clear();
            for (int lon = -180; lon < 180; lon++)
            {
                Shade shade = model is null ? Shade.NoScenery : ShadeOf(model, new TileCoordinate(lat, lon));
                if (row.Count > 0 && row[^1].Shade == shade && row[^1].East == lon - 1) row[^1] = row[^1] with { East = lon };
                else row.Add(new Run(lon, lon, shade));
            }
        }
        RebuildSceneryEdges(model);
        InvalidateVisual();
    }

    /// <summary>The outline of the tiles X-Plane has: every side between a tile it has and one it lacks (or the world's edge).</summary>
    private void RebuildSceneryEdges(TileMapModel? model)
    {
        _sceneryEdges.Clear();
        if (model is null || model.AvailableCount == 0) return;
        bool Has(int lat, int lon) => lat is >= -90 and < 90 && lon is >= -180 and < 180 && model.IsAvailable(new TileCoordinate(lat, lon));
        for (int lat = -90; lat < 90; lat++)
        {
            for (int lon = -180; lon < 180; lon++)
            {
                if (!Has(lat, lon)) continue;
                if (!Has(lat, lon - 1)) _sceneryEdges.Add(new Edge(lon, lat, lon, lat + 1));
                if (!Has(lat, lon + 1)) _sceneryEdges.Add(new Edge(lon + 1, lat, lon + 1, lat + 1));
                if (!Has(lat - 1, lon)) _sceneryEdges.Add(new Edge(lon, lat, lon + 1, lat));
                if (!Has(lat + 1, lon)) _sceneryEdges.Add(new Edge(lon, lat + 1, lon + 1, lat + 1));
            }
        }
    }

    private static Shade ShadeOf(TileMapModel model, TileCoordinate tile)
    {
        bool picked = model.IsSelected(tile);
        return model.StateOf(tile) switch
        {
            MapTileState.Building => Shade.Building,
            MapTileState.Failed => Shade.Failed,
            MapTileState.Built => picked ? Shade.PickedBuilt : Shade.Built,
            _ => picked ? Shade.Picked : model.IsAvailable(tile) ? Shade.Land : Shade.NoScenery,
        };
    }

    private void DrawStreetMap(DrawingContext dc, double width, double height)
    {
        if (_streetMapStopped || _root is null) return;
        if (_streetMap is null)
        {
            _streetMap = _streetMapFactory();
            _streetMap.TileLoaded += OnStreetTileLoaded;
        }
        double pixelsPerDip = Scaling;
        int zoom = StreetZoom(_scale, pixelsPerDip);
        int n = 1 << zoom;
        int x0 = Math.Clamp((int)Math.Floor(ScreenToWorldX(0) * n), 0, n - 1), x1 = Math.Clamp((int)Math.Floor(ScreenToWorldX(width) * n), 0, n - 1);
        int y0 = Math.Clamp((int)Math.Floor(ScreenToWorldY(0) * n), 0, n - 1), y1 = Math.Clamp((int)Math.Floor(ScreenToWorldY(height) * n), 0, n - 1);
        var missing = new List<StreetMapTile>();
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                var tile = new StreetMapTile(zoom, x, y);
                Rect rect = WorldRect(x, y, n, pixelsPerDip);
                if (_streetMap.TryGet(tile) is { } image)
                {
                    dc.DrawImage(image, rect);
                    continue;
                }
                missing.Add(tile);
                // Meanwhile, the part of a coarser tile in memory.
                for (int up = 1; up <= Math.Min(zoom, 8); up++)
                {
                    if (_streetMap.TryGet(new StreetMapTile(zoom - up, x >> up, y >> up)) is not { } coarser) continue;
                    using (dc.PushClip(rect))
                        dc.DrawImage(coarser, WorldRect(x >> up, y >> up, n >> up, pixelsPerDip));
                    break;
                }
            }
        }
        double cx = _centerX * n, cy = _centerY * n;
        _streetMap.Want([.. missing.OrderBy(t => (t.X + 0.5 - cx) * (t.X + 0.5 - cx) + (t.Y + 0.5 - cy) * (t.Y + 0.5 - cy))]);
    }

    internal static int StreetZoom(double worldWidth, double scaling) =>
        Math.Clamp((int)Math.Round(Math.Log2(worldWidth * scaling / 256)), 0, StreetMapTiles.MaxZoom);

    private void DrawTiles(DrawingContext dc, double width, double height)
    {
        IBrush?[] fills = ShowStreetMap ? Colours.StreetFill : Colours.PlainFill;
        var (west, north) = ToGeo(new Point(0, 0));
        var (east, south) = ToGeo(new Point(width, height));
        int firstLat = Math.Max((int)Math.Floor(south), -86), lastLat = Math.Min((int)Math.Floor(north), 85);
        for (int lat = firstLat; lat <= lastLat; lat++)
        {
            double top = ToScreen(0, Math.Min(lat + 1, MaxLatitude)).Y, bottom = ToScreen(0, Math.Max(lat, -MaxLatitude)).Y;
            foreach (Run run in _rows[lat + 90])
            {
                if (run.East + 1 < west || run.West > east || fills[(int)run.Shade] is not { } fill) continue;
                double left = ToScreen(Math.Max(run.West, west - 1), 0).X, right = ToScreen(Math.Min(run.East + 1, east + 1), 0).X;
                dc.DrawRectangle(fill, null, new Rect(left, top, right - left, bottom - top));
            }
        }
    }

    private void DrawGrid(DrawingContext dc, double width, double height)
    {
        var (west, north) = ToGeo(new Point(0, 0));
        var (east, south) = ToGeo(new Point(width, height));
        int step = PixelsPerDegree >= GridFrom ? 1 : 10;
        Palette colours = Colours;
        IPen degree = ShowStreetMap ? colours.StreetDegreePen : colours.DegreePen, tenDegrees = ShowStreetMap ? colours.StreetTenDegreePen : colours.TenDegreePen;
        double top = ToScreen(0, MaxLatitude).Y, bottom = ToScreen(0, -MaxLatitude).Y;
        for (int lon = (int)Math.Ceiling(Math.Max(west, -180) / step) * step; lon <= Math.Min(east, 180); lon += step)
        {
            double x = MapDrawing.LineCenter(ToScreen(lon, 0).X, Scaling);
            dc.DrawLine(lon % 10 == 0 ? tenDegrees : degree, new Point(x, top), new Point(x, bottom));
        }
        double left = ToScreen(-180, 0).X, right = ToScreen(180, 0).X;
        for (int lat = (int)Math.Ceiling(Math.Max(south, -85) / step) * step; lat <= Math.Min(north, 85); lat += step)
        {
            double y = MapDrawing.LineCenter(ToScreen(0, lat).Y, Scaling);
            dc.DrawLine(lat % 10 == 0 ? tenDegrees : degree, new Point(left, y), new Point(right, y));
        }
    }

    private void DrawSceneryEdges(DrawingContext dc, double width, double height)
    {
        if (_sceneryEdges.Count == 0) return;
        var (west, north) = ToGeo(new Point(0, 0));
        var (east, south) = ToGeo(new Point(width, height));
        IPen pen = ShowStreetMap ? Colours.StreetSceneryPen : Colours.SceneryPen;
        foreach (Edge edge in _sceneryEdges)
        {
            if (edge.East < west || edge.West > east || edge.North < south || edge.South > north) continue;
            dc.DrawLine(pen,
                ToScreen(edge.West, Math.Clamp(edge.South, -MaxLatitude, MaxLatitude)),
                ToScreen(edge.East, Math.Clamp(edge.North, -MaxLatitude, MaxLatitude)));
        }
    }

    /// <summary>The finer textures near airports (when the rules are on), then the runways over them.</summary>
    private void DrawAirports(DrawingContext dc, double width, double height)
    {
        var (west, north) = ToGeo(new Point(0, 0));
        var (east, south) = ToGeo(new Point(width, height));
        int firstLat = Math.Max((int)Math.Floor(south), -85), lastLat = Math.Min((int)Math.Floor(north), 84);
        int firstLon = Math.Max((int)Math.Floor(west), -180), lastLon = Math.Min((int)Math.Floor(east), 179);

        if (AirportPreview is { } preview)
        {
            var view = (Bounds.Size, _scale, _centerX, _centerY, Scaling);
            if (_airportBitmapView != view || !_airportComplete)
                DrawAirportTextures(preview, firstLat, lastLat, firstLon, lastLon, view);

            if (_airportBitmap is { } bitmap)
            {
                DrawAirportLayer(dc, bitmap, new Rect(Bounds.Size));
            }
        }

        // Runways only once they are long enough to read as lines, not dots.
        if (PixelsPerDegree < RunwaysFrom) return;
        for (int lat = firstLat; lat <= lastLat; lat++)
        {
            for (int lon = firstLon; lon <= lastLon; lon++)
            {
                if (!_runwaysByTile.TryGetValue(new TileCoordinate(lat, lon), out List<Runway>? runways)) continue;
                foreach (Runway runway in runways)
                {
                    Point a = ToScreen(runway.Lon1, runway.Lat1), b = ToScreen(runway.Lon2, runway.Lat2);
                    dc.DrawLine(RunwayCasing, a, b);
                    dc.DrawLine(RunwayPen, a, b);
                }
            }
        }
    }

    private void DrawAirportTextures(AirportZoomPreview preview, int firstLat, int lastLat, int firstLon, int lastLon,
        (Size Size, double Scale, double X, double Y, double Dpi) view)
    {
        ReleaseAirportBitmap();
        _airportBitmapView = view;
        _airportComplete = true;
        int computed = 0;
        var draws = new List<(Rect Area, IBrush Fill)>();
        for (int lat = firstLat; lat <= lastLat; lat++)
        {
            for (int lon = firstLon; lon <= lastLon; lon++)
            {
                var tile = new TileCoordinate(lat, lon);
                if (!_preview.TryGetValue(tile, out IReadOnlyList<FinerTexture>? textures))
                {
                    if (computed == PreviewTilesPerFrame)
                    {
                        _airportComplete = false;
                        continue;
                    }
                    _preview[tile] = textures = preview.TexturesOf(tile);
                    computed++;
                }
                foreach (FinerTexture texture in textures)
                {
                    IBrush fill = FinerFills[Math.Clamp(texture.Zoom - preview.BaseZoom - 1, 0, FinerFills.Length - 1)];
                    draws.Add((new Rect(ToScreen(texture.West, texture.North), ToScreen(texture.East, texture.South)), fill));
                }
            }
        }
        if (!_airportComplete) QueueRedraw();
        if (draws.Count > 0) _airportBitmap = RenderAirportTextures(view.Size, view.Dpi, draws);
    }

    internal static RenderTargetBitmap RenderAirportTextures(Size view, double scaling, IReadOnlyList<(Rect Area, IBrush Fill)> draws)
    {
        var size = new PixelSize(checked((int)Math.Ceiling(view.Width * scaling)),
            checked((int)Math.Ceiling(view.Height * scaling)));
        var bitmap = new RenderTargetBitmap(size, new Vector(96 * scaling, 96 * scaling));
        try
        {
            using (DrawingContext layer = bitmap.CreateDrawingContext())
                foreach (var (area, fill) in draws)
                    layer.DrawRectangle(fill, null, area);
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    internal static void DrawAirportLayer(DrawingContext context, Bitmap layer, Rect rect)
    {
        // The drawing API samples the bitmap in physical pixels.
        var source = new Rect(0, 0, rect.Width * layer.Dpi.X / 96, rect.Height * layer.Dpi.Y / 96);
        using (context.PushOpacity(0.45)) context.DrawImage(layer, source, rect);
    }

    private void ReleaseAirportBitmap()
    {
        _airportBitmap?.Dispose();
        _airportBitmap = null;
        _airportComplete = false;
    }

    private void DrawLabels(DrawingContext dc, double width, double height)
    {
        IBrush brush = ShowStreetMap ? Colours.StreetLabel : Colours.Label;
        var (west, north) = ToGeo(new Point(0, 0));
        var (east, south) = ToGeo(new Point(width, height));
        for (int lat = Math.Max((int)Math.Floor(south), -85); lat <= Math.Min((int)Math.Floor(north), 84); lat++)
        {
            for (int lon = Math.Max((int)Math.Floor(west), -180); lon <= Math.Min((int)Math.Floor(east), 179); lon++)
            {
                FormattedText text = MapDrawing.Text(new TileCoordinate(lat, lon).Name, Math.Min(14, PixelsPerDegree / 6),
                    brush, CultureInfo.InvariantCulture);
                Point corner = ToScreen(lon, lat + 1);
                dc.DrawText(text, new Point(corner.X + 4, corner.Y + 3));
            }
        }
    }

    /// <summary>
    /// Names the cities big enough for the zoom, most important first, each beside its dot (right, else left); a name that
    /// would overlap one already placed is left out.
    /// </summary>
    private void DrawCities(DrawingContext dc, double width, double height)
    {
        if (Cities is not { } cities) return;
        double zoom = Math.Log2(_scale / 256) + CityZoomBias;
        IBrush text = ShowStreetMap ? StreetCityText : Colours.CityText;
        IPen halo = ShowStreetMap ? StreetCityHalo : Colours.CityHalo;
        var placed = new List<Rect>();
        foreach (GlobalCity city in cities)
        {
            if (city.MinZoom > zoom || placed.Count >= MaxCityOccupancy) break;
            Point at = ToScreen(city.Lon, city.Lat);
            if (at.X < -100 || at.X > width + 100 || at.Y < -20 || at.Y > height + 20 || Math.Abs(city.Lat) > MaxLatitude) continue;
            if (CityLabel(city) is not { } label || !MapDrawing.HasArea(label.Bounds.Size)) continue;
            Rect bounds = label.Bounds;
            double radius = city.IsCapital ? 3.2 : 2.4;
            Rect right = new(at.X + radius + 3, at.Y - bounds.Height / 2 - 1, bounds.Width + 2, bounds.Height + 2);
            Rect left = new(at.X - radius - 3 - bounds.Width - 2, right.Y, right.Width, right.Height);
            Rect box = Overlaps(placed, right) ? left : right;
            if (Overlaps(placed, box)) continue;
            placed.Add(box);
            placed.Add(new Rect(at.X - radius - 1, at.Y - radius - 1, 2 * radius + 2, 2 * radius + 2));
            dc.DrawEllipse(text, halo, at, radius, radius);
            using (dc.PushTransform(Matrix.CreateTranslation(box.X + 1 - bounds.X, box.Y + 1 - bounds.Y)))
            {
                dc.DrawGeometry(null, halo, label);
                dc.DrawGeometry(text, null, label);
            }
        }

        static bool Overlaps(List<Rect> placed, Rect box)
        {
            foreach (Rect other in placed)
            {
                if (OrthoStreamXP.Gui.Cities.Overlap(other, box)) return true;
            }
            return false;
        }
    }

    /// <summary>A city's name as outlines (so it can have a halo), made once: capitals and the largest cities stand out.</summary>
    private Geometry? CityLabel(GlobalCity city)
    {
        if (_cityLabels.TryGetValue(city, out Geometry? label)) return label;
        bool major = city.IsCapital || city.MinZoom < 4;
        FormattedText text = MapDrawing.Text(city.Name, city.IsCapital ? 13.5 : major ? 12.5 : 11.5, Brushes.Black,
            CultureInfo.InvariantCulture, major ? FontWeight.SemiBold : FontWeight.Normal);
        return _cityLabels[city] = text.BuildGeometry(default);
    }

    private IEnumerable<TileCoordinate> TilesIn(Point a, Point b)
    {
        var (lon1, lat1) = ToGeo(a);
        var (lon2, lat2) = ToGeo(b);
        int west = Math.Max((int)Math.Floor(Math.Min(lon1, lon2)), -180), east = Math.Min((int)Math.Floor(Math.Max(lon1, lon2)), 179);
        int south = Math.Max((int)Math.Floor(Math.Min(lat1, lat2)), -90), north = Math.Min((int)Math.Floor(Math.Max(lat1, lat2)), 89);
        for (int lat = south; lat <= north; lat++)
        {
            for (int lon = west; lon <= east; lon++) yield return new TileCoordinate(lat, lon);
        }
    }

    internal TileCoordinate? TileAt(Point at)
    {
        if (_scale <= 0 || !new Rect(Bounds.Size).Contains(at)) return null;
        var (lon, lat) = ToGeo(at);
        return lon is >= -180 and < 180 && Math.Abs(lat) < MaxLatitude
            ? new TileCoordinate((int)Math.Floor(lat), (int)Math.Floor(lon)) : null;
    }

    /// <summary>Web Mercator from 0 at 180°W to 1 at 180°E.</summary>
    private static double WorldX(double lon) => (lon + 180) / 360;

    /// <summary>Web Mercator from 0 at the top (85.05°N) to 1 at the bottom.</summary>
    private static double WorldY(double lat)
    {
        if (lat >= MaxLatitude) return 0;
        if (lat <= -MaxLatitude) return 1;
        double phi = lat * Math.PI / 180;
        return (1 - Math.Log(Math.Tan(Math.PI / 4 + phi / 2)) / Math.PI) / 2;
    }

    private double ScreenToWorldX(double x) => _centerX + (x - Bounds.Width / 2) / _scale;

    private double ScreenToWorldY(double y) => _centerY + (y - Bounds.Height / 2) / _scale;

    internal Point ToScreen(double lon, double lat) =>
        new((WorldX(lon) - _centerX) * _scale + Bounds.Width / 2, (WorldY(lat) - _centerY) * _scale + Bounds.Height / 2);

    internal (double Lon, double Lat) ToGeo(Point p)
    {
        double y = ScreenToWorldY(p.Y);
        return (ScreenToWorldX(p.X) * 360 - 180, Math.Atan(Math.Sinh(Math.PI * (1 - 2 * y))) * 180 / Math.PI);
    }

    /// <summary>A street-map tile's place on screen, on whole device pixels so neighbours meet without a seam.</summary>
    internal Rect WorldRect(int x, int y, int n, double pixelsPerDip)
    {
        double Snap(double value) => MapDrawing.Snap(value, pixelsPerDip);
        double left = Snap(((double)x / n - _centerX) * _scale + Bounds.Width / 2), right = Snap(((double)(x + 1) / n - _centerX) * _scale + Bounds.Width / 2);
        double top = Snap(((double)y / n - _centerY) * _scale + Bounds.Height / 2), bottom = Snap(((double)(y + 1) / n - _centerY) * _scale + Bounds.Height / 2);
        return new Rect(left, top, right - left, bottom - top);
    }

    private static Color ColorOf(IBrush brush) => brush is ISolidColorBrush solid ? solid.Color : Colors.Gray;

    private static ImmutableSolidColorBrush Solid(Color color) => new ImmutableSolidColorBrush(color);

    /// <summary>Tiles <see cref="West"/> to <see cref="East"/> (inclusive) of one row, all of one shade.</summary>
    private readonly record struct Run(int West, int East, Shade Shade);

    /// <summary>One side of a tile, in degrees: west to east along a parallel, or south to north along a meridian.</summary>
    private readonly record struct Edge(int West, int South, int East, int North);

    /// <summary>
    /// The map's brushes and pens, made from the theme's colours: the plain map draws the land in a wash of the text colour
    /// over the background, and the picked, built, building and failed tiles in the accent and status colours; over the
    /// street map the tiles X-Plane has are left clear, the others greyed out and the states translucent. Either way an
    /// outline goes round the tiles X-Plane has.
    /// </summary>
    private sealed class Palette
    {
        public Palette(Color background, Color ink, Color picked, Color built, Color building, Color failed)
        {
            Color pickedBuilt = Mix(picked, built);
            Outside = Solid(background);
            Ocean = Solid(Mix(background, ink, 0.04));
            PlainFill = [null, Solid(Mix(background, ink, 0.22)), Solid(picked), Solid(built), Solid(pickedBuilt), Solid(building), Solid(failed)];
            // The tiles X-Plane lacks are greyed out (a light veil alone vanishes over OpenStreetMap's light colours).
            StreetFill = [Solid(WithAlpha(Mix(background, ink, 0.15), 0xB0)), null, Solid(WithAlpha(picked, 0x88)), Solid(WithAlpha(built, 0x80)),
                Solid(WithAlpha(pickedBuilt, 0x88)), Solid(WithAlpha(building, 0x90)), Solid(WithAlpha(failed, 0x90))];
            DegreePen = (new Pen(Solid(WithAlpha(ink, 0x22)), 1)).ToImmutable();
            TenDegreePen = (new Pen(Solid(WithAlpha(ink, 0x55)), 1)).ToImmutable();
            StreetDegreePen = (new Pen(Solid(WithAlpha(StreetInk, 0x50)), 1)).ToImmutable();
            StreetTenDegreePen = (new Pen(Solid(WithAlpha(StreetInk, 0x90)), 1)).ToImmutable();
            SceneryPen = (new Pen(Solid(WithAlpha(ink, 0xB0)), 1.5)).ToImmutable();
            StreetSceneryPen = (new Pen(Solid(WithAlpha(StreetInk, 0xD0)), 1.5)).ToImmutable();
            Label = Solid(WithAlpha(ink, 0xC0));
            StreetLabel = Solid(WithAlpha(StreetInk, 0xD0));
            CityText = Solid(ink);
            CityHalo = (new Pen(Solid(WithAlpha(background, 0xD0)), 3) { LineJoin = PenLineJoin.Round, LineCap = PenLineCap.Round }).ToImmutable();
            RectangleFill = Solid(WithAlpha(picked, 0x30));
            RectanglePen = (new Pen(Solid(picked), 1.5) { DashStyle = DashStyle.Dash }).ToImmutable();
        }

        public IBrush Outside { get; }
        public IBrush Ocean { get; }

        /// <summary>A fill per <see cref="Shade"/>, null for none.</summary>
        public IBrush?[] PlainFill { get; }
        public IBrush?[] StreetFill { get; }
        public IPen DegreePen { get; }
        public IPen TenDegreePen { get; }
        public IPen StreetDegreePen { get; }
        public IPen StreetTenDegreePen { get; }

        /// <summary>The outline of the tiles X-Plane has.</summary>
        public IPen SceneryPen { get; }
        public IPen StreetSceneryPen { get; }
        public IBrush Label { get; }
        public IBrush StreetLabel { get; }
        public IBrush CityText { get; }
        public IPen CityHalo { get; }
        public IBrush RectangleFill { get; }
        public IPen RectanglePen { get; }

        private static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

        private static Color Mix(Color a, Color b, double share = 0.5) => Color.FromRgb(
            (byte)Math.Round(a.R + (b.R - a.R) * share), (byte)Math.Round(a.G + (b.G - a.G) * share), (byte)Math.Round(a.B + (b.B - a.B) * share));
    }
}
