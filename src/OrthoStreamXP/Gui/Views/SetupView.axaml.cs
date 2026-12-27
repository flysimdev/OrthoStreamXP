using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace OrthoStreamXP.Gui;

internal sealed partial class SetupView : UserControl
{
    private static readonly TimeSpan CacheEditDelay = TimeSpan.FromMilliseconds(300);
    private SetupViewModel? _model;
    private IDisposable? _cacheEdit;
    private int _attachmentGeneration;
    private bool _attached, _revealBuilder;

    public SetupView()
    {
        InitializeComponent();
        CachePath.TextChanging += OnCachePathChanging;
        LayoutUpdated += OnLayoutUpdated;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        BindModel(DataContext as SetupViewModel);
        if (_model is { } model) CachePath.SetCurrentValue(TextBox.TextProperty, model.CacheFolder);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        BindModel(null);
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_attached) BindModel(DataContext as SetupViewModel);
    }

    private void BindModel(SetupViewModel? model)
    {
        if (ReferenceEquals(_model, model)) return;
        ++_attachmentGeneration;
        CancelCacheEdit();
        if (_model is { } old) old.PropertyChanged -= OnModelChanged;
        _model = model;
        _revealBuilder = model?.BuilderShown == true && model.Step == 2;
        if (model is not null) model.PropertyChanged += OnModelChanged;
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_model is not { } model || !ReferenceEquals(sender, model)) return;
        if (e.PropertyName == nameof(SetupViewModel.BuilderShown)) _revealBuilder = model.BuilderShown;
        if (e.PropertyName == nameof(SetupViewModel.Step)) CancelCacheEdit();
    }

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (!_revealBuilder || _model is not { Step: 2 } model || !ReferenceEquals(BuilderView.DataContext, model.Builder)
            || !BuilderView.IsEffectivelyVisible || !BuilderView.IsArrangeValid || BuilderView.Bounds.Width <= 0) return;
        _revealBuilder = false;
        BuilderView.BringIntoView(new Rect(0, 0, BuilderView.Bounds.Width, 1));
    }

    private BindingExpressionBase? CacheBinding => BindingOperations.GetBindingExpressionBase(CachePath, TextBox.TextProperty);

    private void OnCachePathChanging(object? sender, TextChangingEventArgs e)
    {
        CancelCacheEdit();
        if (_model is not { Step: 3 } model || !ReferenceEquals(model, DataContext)
            || string.Equals(CachePath.Text, model.CacheFolder, StringComparison.Ordinal)) return;
        int generation = _attachmentGeneration;
        _cacheEdit = DispatcherTimer.RunOnce(() =>
        {
            if (generation != _attachmentGeneration || !ReferenceEquals(model, _model)) return;
            _cacheEdit = null;
            if (model.Step == 3) CacheBinding?.UpdateSource();
        }, CacheEditDelay);
    }

    private void CommitCachePath(object? sender, RoutedEventArgs e)
    {
        if (_model is not { Step: 3 } model || string.Equals(CachePath.Text, model.CacheFolder, StringComparison.Ordinal)) return;
        CancelCacheEdit();
        CacheBinding?.UpdateSource();
    }

    private void CancelCacheEdit()
    {
        _cacheEdit?.Dispose();
        _cacheEdit = null;
    }
}
