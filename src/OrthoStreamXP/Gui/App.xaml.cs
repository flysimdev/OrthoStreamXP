using System.Windows;
using System.Windows.Threading;

namespace OrthoStreamXP.Gui;

internal sealed partial class App
{
    private MainViewModel? _main;
    private bool _pendingActivation;

    /// <summary>Posts a restore request to the window's dispatcher.</summary>
    internal void RequestActivation()
    {
        if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(ActivateWindow);
    }

    private void ActivateWindow()
    {
        if (MainWindow is not { } window)
        {
            _pendingActivation = true;
            return;
        }
        _pendingActivation = false;
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Until a mount configures it, the log goes only to the Log page.
        Log.Configure(LogOutput.None, null);
        DispatcherUnhandledException += OnUnhandledException;
        _main = new MainViewModel();
        _main.Preferences.Theme.Apply();
        var window = new MainWindow(_main);
        MainWindow = window;
        window.Show();
        if (_pendingActivation) ActivateWindow();
        window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => _ = _main.OnOpenedAsync());
    }

    /// <summary>Logoff or shutdown: unmount quickly, Windows does not wait long.</summary>
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        if (_main?.Mount.IsRunning == true) _main.Mount.StopAsync(hurry: true).Wait(TimeSpan.FromSeconds(4));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Sink = null;
        base.OnExit(e);
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unexpected error in the window", e.Exception);
        MessageBox.Show($"Something went wrong: {e.Exception.GetBaseException().Message}\n\nThe details are in the log.", "OrthoStreamXP",
            MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
