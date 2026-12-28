namespace OrthoStreamXP.Gui;

internal interface IFolderPicker
{
    bool IsBusy { get; }
    Task<string?> PickAsync(string title, string? start, CancellationToken cancellationToken);
}

/// <summary>Serializes folder dialogs and discards results after their context changes.</summary>
internal abstract class FolderPicker : IFolderPicker
{
    private bool _busy;
    public bool IsBusy => _busy;

    public async Task<string?> PickAsync(string title, string? start, CancellationToken cancellationToken)
    {
        if (_busy || cancellationToken.IsCancellationRequested) return null;
        _busy = true;
        try
        {
            RelayCommand.Refresh();
            var result = await PickCoreAsync(title, start, cancellationToken).ConfigureAwait(true);
            return cancellationToken.IsCancellationRequested ? null : result;
        }
        finally
        {
            _busy = false;
            RelayCommand.Refresh();
        }
    }

    protected abstract Task<string?> PickCoreAsync(string title, string? start, CancellationToken cancellationToken);

    public static AsyncRelayCommand Command(IFolderPicker picker, string title, Func<string?> current, Action<string> apply,
        Func<bool> allowed, Func<object?>? context = null, CancellationToken lifetime = default)
    {
        bool CanBrowse() => !picker.IsBusy && allowed();
        return new AsyncRelayCommand(async token =>
        {
            string? start = current();
            object? before = context?.Invoke();
            string? choice = await picker.PickAsync(title, start, token).ConfigureAwait(true);
            if (choice is null || token.IsCancellationRequested || !allowed() || start != current() || !Equals(before, context?.Invoke()))
                return;
            if (!Path.IsPathFullyQualified(choice) || !Directory.Exists(choice))
                throw new IOException("The selected folder is unavailable. Choose an existing local folder.");
            apply(Path.GetFullPath(choice));
        }, CanBrowse, lifetime: lifetime);
    }
}
