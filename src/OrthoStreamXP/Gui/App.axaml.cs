using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace OrthoStreamXP.Gui;

internal sealed partial class App : Application
{
    internal GuiHost? Host { get; set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && Host is { } host)
        {
            if (host.FatalError is { } failure)
            {
                var dialog = new MessageDialog(new MessageDialogModel("OrthoStreamXP could not start", failure.Message, Severity.Error, false), fatal: true);
                dialog.Closed += (_, _) => desktop.Shutdown(1);
                desktop.MainWindow = dialog;
            }
            else
            {
                StartDesktop(desktop, host);
            }
        }
        base.OnFrameworkInitializationCompleted();
    }

    private void StartDesktop(IClassicDesktopStyleApplicationLifetime desktop, GuiHost host)
    {
        Log.Configure(LogOutput.None, null);
        ObservedCommand.PostToUi = action =>
        {
            Dispatcher.UIThread.Post(action, DispatcherPriority.Background);
            return true;
        };

        var main = new MainViewModel(new DesktopFolderPicker(() => desktop.MainWindow));
        main.Preferences.Theme.Apply();
        MacOsMountLifetime? signals = null;
        MacOsSessionObserver? workspace = null;
        bool handlingError = false;
        MainWindow window = null!;
        window = new MainWindow(main, () => _ = UiWork.RunAsync(FinishAsync), AvaloniaTraySurface.Create);
        desktop.MainWindow = window;
        IActivatableLifetime? activation = TryGetFeature(typeof(IActivatableLifetime)) as IActivatableLifetime;
        if (activation is not null) activation.Activated += OnActivated;
        desktop.ShutdownRequested += OnShutdownRequested;
        desktop.Exit += OnExit;
        Dispatcher.UIThread.UnhandledException += OnUnhandledException;
        UiWork.ReportError = Report;
        host.StopAfterLoop = window.RequestSessionEnd;
        window.Opened += Opened;

        if (OperatingSystem.IsMacOS())
        {
            signals = new MacOsMountLifetime(window.RequestSessionEnd);
            workspace = new MacOsSessionObserver(window.RequestSessionEnd);
        }
        if (OperatingSystem.IsWindows()) Win32Properties.AddWndProcHookCallback(window, WindowsSessionEnding);

        void Opened(object? sender, EventArgs e)
        {
            window.Opened -= Opened;
            host.Activations.Opened(window.Restore);
            Dispatcher.UIThread.Post(() => UiWork.Observe(main.OnOpenedAsync, main.Lifetime), DispatcherPriority.Background);
        }

        void OnActivated(object? sender, ActivatedEventArgs e)
        {
            if (e.Kind == ActivationKind.Reopen) host.Activations.Request();
        }

        void OnShutdownRequested(object? sender, ShutdownRequestedEventArgs e)
        {
            if (window.Committed) return;
            e.Cancel = true;
            window.RequestClose();
        }

        void OnUnhandledException(object? sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Log.Error("Unexpected error in the OrthoStreamXP window", e.Exception);
            if (e.Exception is not (InvalidOperationException or IOException or ArgumentException)) return;
            e.Handled = true;
            Report(e.Exception);
        }

        void Report(Exception error)
        {
            if (handlingError || window.Committed) return;
            handlingError = true;
            Dispatcher.UIThread.Post(() => UiWork.Observe(async () =>
            {
                try
                {
                    await window.ReportAsync($"Something went wrong: {error.GetBaseException().Message}\n\nThe details are in the log.", Severity.Error)
                        .ConfigureAwait(true);
                }
                finally { handlingError = false; }
            }));
        }

        nint WindowsSessionEnding(nint handle, uint message, nint wParam, nint lParam, ref bool handled)
        {
            const uint queryEndSession = 0x0011, endSession = 0x0016;
            if (message == queryEndSession)
            {
                // The system asks all windows before committing to ending the session.
                handled = true;
                return 1;
            }
            if (message == endSession && wParam != 0)
            {
                if (!window.RequestSessionEnd().Wait(TimeSpan.FromSeconds(4)))
                    Log.Warning("Windows session end exceeded the mount detachment deadline");
                handled = true;
            }
            return 0;
        }

        async Task FinishAsync()
        {
            bool updating = window.HasUpdate;
            Exception? failure = null;
            host.Activations.Stop();
            window.CloseDialog();
            try
            {
                foreach (TileMapView map in window.GetVisualDescendants().OfType<TileMapView>()) map.StopStreetMap();
                main.SaveBuildChoices();
                await main.StopBackgroundWorkAsync().WaitAsync(TimeSpan.FromSeconds(4)).ConfigureAwait(true);
                main.Dispose();
            }
            catch (Exception ex)
            {
                failure = ex;
                Log.Error("Could not finish desktop background work at exit", ex);
            }
            try
            {
                await host.StopWatcherAsync(requireSuccess: updating).ConfigureAwait(true);
                window.Dispose();
                if (updating) window.DispatchUpdate(failure is null);
            }
            catch (Exception ex)
            {
                failure ??= ex;
                Log.Error("Could not complete desktop shutdown", ex);
            }
            try
            {
                if (OperatingSystem.IsMacOS())
                {
                    workspace?.Dispose();
                    if (signals is not null) await signals.DisposeAsync().ConfigureAwait(true);
                }
                if (OperatingSystem.IsWindows()) Win32Properties.RemoveWndProcHookCallback(window, WindowsSessionEnding);
                host.StopAfterLoop = null;
            }
            catch (Exception ex)
            {
                failure ??= ex;
                Log.Error("Could not release desktop session observers", ex);
            }
            try
            {
                if (updating && failure is not null && window.IsVisible)
                    await window.ReportUpdateFailureAsync(failure.GetBaseException().Message).ConfigureAwait(true);
            }
            finally
            {
                desktop.Shutdown(updating && failure is not null ? 1 : 0);
            }
        }

        void OnExit(object? sender, ControlledApplicationLifetimeExitEventArgs e)
        {
            if (activation is not null) activation.Activated -= OnActivated;
            desktop.ShutdownRequested -= OnShutdownRequested;
            desktop.Exit -= OnExit;
            Dispatcher.UIThread.UnhandledException -= OnUnhandledException;
            UiWork.ReportError = null;
            ObservedCommand.PostToUi = null;
            main.LogPage.Dispose();
        }
    }
}
