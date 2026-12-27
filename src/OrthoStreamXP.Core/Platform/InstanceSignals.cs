using System.Threading.Channels;

namespace OrthoStreamXP;

internal sealed class InstanceSignals
{
    private readonly Channel<bool> _requests = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true,
    });

    public bool Queue() => _requests.Writer.TryWrite(true);

    public void Close() => _requests.Writer.TryComplete();

    public async Task WatchAsync(Action activate, CancellationToken cancellationToken)
    {
        while (await _requests.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!_requests.Reader.TryRead(out _)) continue;
            cancellationToken.ThrowIfCancellationRequested();
            activate();
        }
    }
}

internal sealed class SecondaryInstance : IInstance
{
    private SecondaryInstance() { }

    public static SecondaryInstance Signaled { get; } = new();
    public bool IsPrimary => false;
    public Task WatchAsync(Action activate, CancellationToken cancellationToken) => Task.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
