namespace OrthoStreamXP.Gui;

/// <summary>Coalesces instance requests until the window is ready to accept them.</summary>
internal sealed class ActivationRequests(Action<Action> post)
{
    private Action? _restore;
    private int _pending, _stopping, _ready;

    public void Request()
    {
        if (Volatile.Read(ref _stopping) != 0 || Interlocked.Exchange(ref _pending, 1) != 0) return;
        if (Volatile.Read(ref _ready) != 0) post(Flush);
    }

    public void Opened(Action restore)
    {
        _restore = restore;
        Volatile.Write(ref _ready, 1);
        Flush();
    }

    public void Stop()
    {
        Interlocked.Exchange(ref _stopping, 1);
        _restore = null;
    }

    private void Flush()
    {
        if (Volatile.Read(ref _stopping) != 0 || _restore is not { } restore) return;
        if (Interlocked.Exchange(ref _pending, 0) != 0) restore();
    }
}
