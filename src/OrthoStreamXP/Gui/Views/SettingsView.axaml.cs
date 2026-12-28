using System.ComponentModel;
using Avalonia;

using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace OrthoStreamXP.Gui;

internal sealed partial class SettingsView : UserControl
{
    private static readonly TimeSpan ToastIn = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan ToastOut = TimeSpan.FromMilliseconds(400);
    private readonly DoubleTransition _toastTransition = new() { Property = OpacityProperty };
    private SettingsViewModel? _model;
    private IDisposable? _hideToast;

    public SettingsView()
    {
        InitializeComponent();
        _ = new StickyHeader(Scroller, PreviewPin, pinned =>
        {
            PreviewPin.Classes.Set("pinned", pinned);
            PreviewPinLayer.Classes.Set("pinned", pinned);
        });
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        SetModel(DataContext as SettingsViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        SetModel(null);
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (this.IsAttachedToVisualTree()) SetModel(DataContext as SettingsViewModel);
    }

    private void SetModel(SettingsViewModel? model)
    {
        if (ReferenceEquals(_model, model)) return;
        if (_model is { } previous) previous.PropertyChanged -= OnModelChanged;
        _model = model;
        CancelToastHide();
        Toast.Transitions = null;
        Toast.Opacity = 0;
        Toast.IsVisible = false;
        Toast.Transitions = [_toastTransition];
        if (model is null) return;
        model.PropertyChanged += OnModelChanged;
        if (model.ShowToast) UpdateToast(show: true);
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_model is { } model && ReferenceEquals(sender, model) && e.PropertyName == nameof(SettingsViewModel.ShowToast))
            UpdateToast(model.ShowToast);
    }

    private void UpdateToast(bool show)
    {
        CancelToastHide();
        _toastTransition.Duration = show ? ToastIn : ToastOut;
        if (show)
        {
            Toast.IsVisible = true;
            Toast.Opacity = 1;
        }
        else
        {
            Toast.Opacity = 0;
            _hideToast = DispatcherTimer.RunOnce(() =>
            {
                _hideToast = null;
                Toast.IsVisible = false;
            }, ToastOut);
        }
    }

    private void CancelToastHide()
    {
        _hideToast?.Dispose();
        _hideToast = null;
    }
}
