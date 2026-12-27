using System.ComponentModel;
using System.Windows.Input;

namespace OrthoStreamXP.Gui;

/// <summary>A command that participates in explicit, coalesced UI invalidation.</summary>
internal abstract class ObservedCommand : ICommand
{
    private static readonly object Gate = new();
    private static readonly List<WeakReference<ObservedCommand>> Observers = [];
    private WeakReference<ObservedCommand>? _registration;
    private EventHandler? _changed;
    private static int _pending;

    /// <summary>Returns false when the UI dispatcher is shutting down.</summary>
    internal static Func<Action, bool>? PostToUi { get; set; }

    public event EventHandler? CanExecuteChanged
    {
        add
        {
            if (value is null) return;
            lock (Gate)
            {
                if (_registration is null)
                {
                    Observers.RemoveAll(item => !item.TryGetTarget(out _));
                    _registration = new(this);
                    Observers.Add(_registration);
                }
                _changed += value;
            }
        }
        remove
        {
            lock (Gate)
            {
                _changed -= value;
                if (_changed is null && _registration is not null)
                {
                    Observers.Remove(_registration);
                    _registration = null;
                }
            }
        }
    }

    public abstract bool CanExecute(object? parameter);
    public abstract void Execute(object? parameter);

    internal static void Invalidate()
    {
        lock (Gate)
        {
            Observers.RemoveAll(item => !item.TryGetTarget(out _));
            if (Observers.Count == 0) return;
        }
        if (Interlocked.Exchange(ref _pending, 1) != 0) return;
        if (PostToUi?.Invoke(Dispatch) != true) Interlocked.Exchange(ref _pending, 0);
    }

    private static void Dispatch()
    {
        Interlocked.Exchange(ref _pending, 0);
        foreach (ObservedCommand command in Snapshot())
        {
            EventHandler? handler;
            lock (Gate) handler = command._changed;
            handler?.Invoke(command, EventArgs.Empty);
            if (command is DirectoryCommand folder) UiWork.Observe(() => folder.ProbeAsync(recheck: false));
        }
    }
    public static void RecheckDirectories(CancellationToken lifetime)
    {
        foreach (DirectoryCommand command in Snapshot().OfType<DirectoryCommand>())
            UiWork.Observe(() => command.ProbeAsync(recheck: true, lifetime), lifetime);
    }

    private static List<ObservedCommand> Snapshot()
    {
        List<ObservedCommand> live = [];
        lock (Gate)
        {
            Observers.RemoveAll(item =>
            {
                if (!item.TryGetTarget(out ObservedCommand? command)) return true;
                live.Add(command);
                return false;
            });
        }
        return live;
    }
}

/// <summary>A button's action and optional synchronous predicate.</summary>
internal sealed class RelayCommand(Action execute, Func<bool>? canExecute = null) : ObservedCommand
{
    public override bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;

    public override void Execute(object? parameter)
    {
        if (CanExecute(parameter)) execute();
    }

    public static void Refresh() => Invalidate();
}

/// <summary>A command with the clicked item (or other value) as its parameter.</summary>
internal sealed class RelayCommand<T>(Action<T> execute, Func<T, bool>? canExecute = null) : ObservedCommand
{
    public override bool CanExecute(object? parameter) => parameter is T value ? canExecute?.Invoke(value) ?? true : canExecute is null;

    public override void Execute(object? parameter)
    {
        if (parameter is T value && CanExecute(parameter)) execute(value);
    }
}

/// <summary>Opens folders, files and web pages in the desktop shell.</summary>
internal static class Shell
{
    public static void Open(string target) => _ = RunAsync(target, Platform.Current.Desktop.Open);

    public static void Reveal(string file) => _ = RunAsync(file, Platform.Current.Desktop.Reveal);

    private static async Task RunAsync(string target, Action<string> action)
    {
        try
        {
            if (OperatingSystem.IsMacOS())
                await Task.Run(() => action(target)).ConfigureAwait(false);
            else
                action(target);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or ArgumentException)
        {
            Log.Warning($"Could not open {target}: {ex.Message}");
        }
    }
}
