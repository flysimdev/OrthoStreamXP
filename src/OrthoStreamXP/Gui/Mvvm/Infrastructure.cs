using System.ComponentModel;
using System.Windows.Input;

namespace OrthoStreamXP.Gui;

/// <summary>A button's action; it is re-checked whenever WPF re-checks commands (or <see cref="Refresh"/> asks it to).</summary>
internal sealed class RelayCommand(Action execute, Func<bool>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;

    public void Execute(object? parameter) => execute();

    /// <summary>Asks every button to re-check whether it is enabled (after a change that came from a timer or a task).</summary>
    public static void Refresh() => CommandManager.InvalidateRequerySuggested();
}

/// <summary>A command with the clicked item (or other value) as its parameter.</summary>
internal sealed class RelayCommand<T>(Action<T> execute, Func<T, bool>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => parameter is T value ? canExecute?.Invoke(value) ?? true : canExecute is null;

    public void Execute(object? parameter)
    {
        if (parameter is T value) execute(value);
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

    /// <summary>Lets the user pick a folder; null when they cancel.</summary>
    public static string? PickFolder(string title, string? start)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = title };
        if (!string.IsNullOrWhiteSpace(start) && Directory.Exists(start)) dialog.InitialDirectory = start;
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }
}
