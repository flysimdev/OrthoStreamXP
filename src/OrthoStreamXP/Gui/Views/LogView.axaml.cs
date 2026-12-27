using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace OrthoStreamXP.Gui;

internal sealed partial class LogView : UserControl
{
    private readonly Func<TopLevel, IEnumerable<KeyGesture>?> _copyGestures;
    private readonly Func<TopLevel, string, Task> _writeClipboard;
    private LogViewModel? _model;
    private Visual[] _visibilityPath = [];
    private int _attachmentGeneration;
    private bool _followLast, _scrollPending;

    public LogView() : this(
        static root => root.PlatformSettings?.HotkeyConfiguration.Copy,
        static (root, text) => root.Clipboard?.SetTextAsync(text) ?? Task.CompletedTask)
    {
    }

    internal LogView(Func<TopLevel, IEnumerable<KeyGesture>?> copyGestures, Func<TopLevel, string, Task> writeClipboard)
    {
        _copyGestures = copyGestures;
        _writeClipboard = writeClipboard;
        InitializeComponent();
        Lines.KeyDown += OnLinesKeyDown;
        Lines.AddHandler(ScrollViewer.ScrollChangedEvent, OnScrollChanged);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _visibilityPath = [.. this.GetSelfAndVisualAncestors()];
        foreach (Visual visual in _visibilityPath) visual.PropertyChanged += OnVisibilityChanged;
        BindModel(DataContext as LogViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        BindModel(null);
        foreach (Visual visual in _visibilityPath) visual.PropertyChanged -= OnVisibilityChanged;
        _visibilityPath = [];
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (this.IsAttachedToVisualTree()) BindModel(DataContext as LogViewModel);
    }

    private void BindModel(LogViewModel? model)
    {
        if (ReferenceEquals(_model, model)) return;
        _attachmentGeneration++;
        _scrollPending = _followLast = false;
        if (_model is not null) _model.LinesAdded -= OnLinesAdded;
        _model = model;
        if (model is null) return;
        model.LinesAdded += OnLinesAdded;
        FollowLast();
    }

    private void OnLinesAdded(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, _model)) FollowLast();
    }

    private void FollowLast()
    {
        _followLast = true;
        ScheduleFollow();
    }

    private void OnVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty && IsEffectivelyVisible) ScheduleFollow();
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentDelta.Y != 0) ScheduleFollow();
    }

    private void ScheduleFollow()
    {
        if (!_followLast || _scrollPending || _model is not { } model || !IsEffectivelyVisible) return;
        _scrollPending = true;
        int generation = _attachmentGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            if (generation != _attachmentGeneration || !ReferenceEquals(model, _model)) return;
            _scrollPending = false;
            if (!IsEffectivelyVisible || !ReferenceEquals(Lines.ItemsSource, model.View)) return;
            if (Lines.ItemCount == 0)
            {
                _followLast = false;
                return;
            }

            int last = Lines.ItemCount - 1;
            Lines.ScrollIntoView(last);
            if (Lines.ContainerFromIndex(last) is { } row &&
                row.FindAncestorOfType<ScrollContentPresenter>() is { } viewport &&
                row.TranslatePoint(default, viewport) is { } top)
                _followLast = top.Y < -0.5 || top.Y + row.Bounds.Height > viewport.Bounds.Height + 0.5;
        }, DispatcherPriority.Background);
    }

    private void OnLinesKeyDown(object? sender, KeyEventArgs e)
    {
        if (TopLevel.GetTopLevel(Lines) is not { } root || Lines.SelectedItems is not { Count: > 0 } selected ||
            _copyGestures(root)?.Any(gesture => gesture.Matches(e)) != true) return;

        string text = string.Join(Environment.NewLine, selected.Cast<LogLine>().Select(line => $"{line.Time} {line.Level} {line.Text}"));
        e.Handled = true;
        // Clipboard contention is logged by UiWork without opening a modal error dialog.
        _ = UiWork.Start(() => _writeClipboard(root, text), report: static _ => { });
    }
}
