using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Gui;

internal sealed partial class MainWindow : Window, IDisposable
{
    private readonly MainViewModel _main;
    private readonly ShutdownCoordinator _shutdown;
    private readonly TrayIcon _tray;
    private Window? _dialog;
    private bool _closePrompt;
    private int _handover;
    private readonly DispatcherTimer _availability = new() { Interval = TimeSpan.FromSeconds(2) };

    public MainWindow(MainViewModel main, Action finish, Func<Window, ITraySurface?>? trayFactory = null)
    {
        _main = main;
        DataContext = main;
        InitializeComponent();
        _tray = new TrayIcon(this, trayFactory?.Invoke(this));
        _shutdown = new ShutdownCoordinator(ConfirmCloseAsync,
            () => _main.BuildScenery.IsBuilding || _main.Setup?.Builder.IsBuilding == true,
            () => Task.WhenAll(_main.BuildScenery.StopAndJoinAsync(), _main.Setup?.Builder.StopAndJoinAsync() ?? Task.CompletedTask),
            () => Task.WhenAll(_main.BuildScenery.RequestStopAsync(), _main.Setup?.Builder.RequestStopAsync() ?? Task.CompletedTask),
            _main.Mount.WhenStableAsync, () => !_main.Mount.IsStopped, StopMountForCloseAsync,
            _main.Mount.StopForSessionEndAsync, blocked =>
            {
                if (blocked) _main.Mount.BlockStarts();
                else _main.Mount.AllowStarts();
            }, action => Dispatcher.UIThread.Post(action, DispatcherPriority.Background), finish);

        _main.Home.UpdateOffered += OnAppUpdateOffered;
        _main.Addons.UpdateOffered += OnAddonUpdateOffered;
        _main.Home.UpdateCheckReported += OnUpdateCheckReported;
        _main.Home.XPlaneStarted += OnXPlaneStarted;
        _main.Home.XPlaneQuit += OnXPlaneQuit;
        if (OperatingSystem.IsMacOS())
            KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.Q, KeyModifiers.Meta), Command = new RelayCommand(RequestClose) });
        Activated += OnActivated;
        _availability.Tick += OnAvailabilityTick;
        if (main.StartBackgroundWork) _availability.Start();
    }

    public bool Committed => _shutdown.Committed;

    public void RequestClose()
    {
        if (_shutdown.IsShuttingDown) return;
        CloseDialog();
        _shutdown.RequestClose();
    }

    public Task RequestSessionEnd() => _shutdown.RequestSessionEnd();

    public void Restore()
    {
        if (_shutdown.IsShuttingDown) return;
        ++_handover;
        _tray.ShowWindow();
    }

    public void CloseDialog()
    {
        if (_dialog is { } dialog) dialog.Close(false);
    }

    public Task ReportAsync(string message, Severity severity) =>
        _shutdown.IsShuttingDown || !IsVisible ? Task.CompletedTask :
            ShowDialogAsync(new MessageDialog(new MessageDialogModel("OrthoStreamXP", message, severity, false)));

    private void OnAppUpdateOffered(object? sender, UpdateOffer offer) => UiWork.Observe(async () =>
    {
        if (!_main.Home.IsCurrentOffer(offer) || !await ShowDialogAsync(new UpdateDialog(offer)).ConfigureAwait(true)) return;
        if (!_shutdown.IsShuttingDown) _main.Home.InstallConfirmedUpdate(offer);
    }, _main.Lifetime);

    private void OnAddonUpdateOffered(object? sender, AddonUpdateOffer offer) => UiWork.Observe(async () =>
    {
        if (!_main.Addons.IsCurrentOffer(offer) || !await ShowDialogAsync(new UpdateDialog(offer.Offer)).ConfigureAwait(true)) return;
        if (!_shutdown.IsShuttingDown && _main.Addons.IsCurrentOffer(offer))
            await _main.Addons.InstallAsync(offer.Card).ConfigureAwait(true);
    }, _main.Lifetime);

    private void OnUpdateCheckReported(object? sender, string message) => UiWork.Observe(() => ReportAsync(message, Severity.Info), _main.Lifetime);

    private async Task<bool> ShowDialogAsync(Window dialog)
    {
        if (_dialog is not null || !IsVisible || (_shutdown.IsShuttingDown && !_closePrompt)) return false;
        _dialog = dialog;
        try { return await dialog.ShowDialog<bool>(this).ConfigureAwait(true); }
        finally { _dialog = null; }
    }

    private async Task StopMountForCloseAsync()
    {
        await _main.Mount.StopAsync().ConfigureAwait(true);
        if (_main.Mount.IsStopped || _main.Mount.Problem is not { } problem) return;
        _closePrompt = true;
        try
        {
            await ShowDialogAsync(new MessageDialog(new MessageDialogModel(problem.Title,
                $"{problem.Message} Try stopping the mount again, then close the app.", Severity.Error, false))).ConfigureAwait(true);
        }
        finally { _closePrompt = false; }
    }

    private async Task<bool> ConfirmCloseAsync(int prompt)
    {
        _tray.ShowWindow();
        _closePrompt = true;
        try
        {
            string message = prompt == ShutdownCoordinator.BuildPrompt
                ? "Scenery is being built. Stop the build and close?\n\nThe tiles already built are kept."
                : "OrthoStreamXP is running. If you close it, X-Plane loses the photo scenery.\n\nStop OrthoStreamXP and close?";
            return await ShowDialogAsync(new MessageDialog(new MessageDialogModel("OrthoStreamXP", message, Severity.Warning, true))).ConfigureAwait(true);
        }
        finally
        {
            _closePrompt = false;
        }
    }

    private void OnXPlaneStarted(object? sender, EventArgs e)
    {
        int launch = ++_handover;
        UiWork.Observe(async () =>
        {
            bool handedOver = await XPlaneWindow.HandOverAsync(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(3), _main.Lifetime).ConfigureAwait(true);
            if (handedOver && launch == _handover && IsVisible && !_shutdown.IsShuttingDown && SystemCheck.IsXPlaneRunning() == true)
                _tray.HideWindow();
        }, _main.Lifetime);
    }

    private void OnXPlaneQuit(object? sender, EventArgs e)
    {
        if (IsVisible || _shutdown.IsShuttingDown) return;
        _main.Show(_main.Home);
        Restore();
    }

    private void OnActivated(object? sender, EventArgs e)
    {
        OnAvailabilityTick(sender, e);
        RelayCommand.Refresh();
    }

    private void OnAvailabilityTick(object? sender, EventArgs e)
    {
        if (!IsVisible || _shutdown.IsShuttingDown) return;
        ObservedCommand.RecheckDirectories(_main.Lifetime);
        if (ReferenceEquals(_main.CurrentPage, _main.Cache)) _main.Cache.Map.CheckAge();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (Committed) return;
        e.Cancel = true;
        RequestClose();
    }

    protected override void OnClosed(EventArgs e)
    {
        Activated -= OnActivated;
        _availability.Stop();
        _availability.Tick -= OnAvailabilityTick;
        _main.Home.UpdateOffered -= OnAppUpdateOffered;
        _main.Addons.UpdateOffered -= OnAddonUpdateOffered;
        _main.Home.UpdateCheckReported -= OnUpdateCheckReported;
        _main.Home.XPlaneStarted -= OnXPlaneStarted;
        _main.Home.XPlaneQuit -= OnXPlaneQuit;
        Dispose();
        base.OnClosed(e);
    }
    public void Dispose() => _tray.Dispose();
}
