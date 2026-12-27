namespace OrthoStreamXP.Gui;

/// <summary>A folder action with an asynchronously refreshed availability snapshot.</summary>
internal sealed class DirectoryCommand(Func<string?> folder) : ObservedCommand
{
    private string? _checkedPath;
    private bool _available, _checking;

    public override bool CanExecute(object? parameter) => _available;

    public override void Execute(object? parameter) => UiWork.Observe(async () =>
    {
        string? path = folder();
        if (path is null || !await Task.Run(() => Directory.Exists(path)).ConfigureAwait(true) || path != folder()) return;
        Shell.Open(path);
    });

    public async Task ProbeAsync(bool recheck, CancellationToken lifetime = default)
    {
        if (_checking || lifetime.IsCancellationRequested) return;
        string? path = folder();
        if (!recheck && path == _checkedPath) return;
        _checking = true;
        try
        {
            bool exists = path is not null && await Task.Run(() => Directory.Exists(path), lifetime).ConfigureAwait(true);
            if (lifetime.IsCancellationRequested || path != folder()) return;
            bool changed = exists != _available;
            _checkedPath = path;
            _available = exists;
            if (changed) RelayCommand.Refresh();
        }
        finally
        {
            _checking = false;
        }
    }
}
