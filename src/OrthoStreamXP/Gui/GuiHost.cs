using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace OrthoStreamXP.Gui;

/// <summary>Owns the desktop loop and joins the instance watcher before the election handle is released.</summary>
internal sealed class GuiHost : IDisposable
{
    internal const string InterFamily = "avares://Avalonia.Fonts.Inter/Assets#Inter";

    private readonly CancellationTokenSource _shutdown = new();
    private Task? _watcher;
    public Exception? FatalError { get; }
    public ActivationRequests Activations { get; } = new(action => Dispatcher.UIThread.Post(action, DispatcherPriority.Background));
    public Func<Task>? StopAfterLoop { get; set; }

    private GuiHost(IInstance? instance, Exception? fatalError)
    {
        FatalError = fatalError;
        if (instance is not null && fatalError is null)
            _watcher = instance.WatchAsync(Activations.Request, _shutdown.Token);
    }

    public static int Run(string[] args, IInstance? instance, Exception? fatalError)
    {
        using var host = new GuiHost(instance, fatalError);
        try
        {
            return AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont()
                .With(new FontManagerOptions { DefaultFamilyName = InterFamily })
                .AfterSetup(builder => ((App)builder.Instance!).Host = host)
                .StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
        }
        finally
        {
            host.StopAfterLoop?.Invoke().GetAwaiter().GetResult();
        }
    }

    public async Task StopWatcherAsync(bool requireSuccess = false)
    {
        Activations.Stop();
        await _shutdown.CancelAsync().ConfigureAwait(false);
        if (_watcher is not { } watcher) return;
        try { await watcher.ConfigureAwait(false); }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
        catch (Exception ex) when (!requireSuccess) { Log.Error("The instance activation listener failed", ex); }
    }

    public void Dispose()
    {
        StopWatcherAsync().GetAwaiter().GetResult();
        Log.Sink = null;
        Log.StepSink = null;
        _shutdown.Dispose();
    }
}
