using System.Collections.Concurrent;
using OrthoStreamXP.Gui;

namespace OrthoStreamXP.Tests;

[CollectionDefinition(nameof(CommandDispatchTests), DisableParallelization = true)]
public sealed class CommandDispatchTests;

[Collection(nameof(CommandDispatchTests))]
public sealed class CommandTests : IDisposable
{
    private readonly ConcurrentQueue<Action> _posted = new();
    private readonly Func<Action, bool>? _savedPost = ObservedCommand.PostToUi;

    public CommandTests()
    {
        ObservedCommand.PostToUi = action =>
        {
            _posted.Enqueue(action);
            return true;
        };
    }

    public void Dispose()
    {
        while (_posted.TryDequeue(out Action? action)) action();
        ObservedCommand.PostToUi = _savedPost;
    }

    [Fact]
    public async Task Refresh_posts_once_from_a_worker_and_allows_a_nested_request()
    {
        var command = new RelayCommand(() => { });
        int calls = 0;
        EventHandler handler = (sender, _) =>
        {
            Assert.Same(command, sender);
            if (++calls == 1) RelayCommand.Refresh();
        };
        command.CanExecuteChanged += handler;
        try
        {
            await Task.Run(() =>
            {
                RelayCommand.Refresh();
                RelayCommand.Refresh();
            }, TestContext.Current.CancellationToken);

            Assert.Equal(0, calls);
            Assert.Single(_posted)();
            Assert.True(_posted.TryDequeue(out _));
            Assert.Single(_posted)();
            Assert.True(_posted.TryDequeue(out _));
            Assert.Equal(2, calls);
        }
        finally
        {
            command.CanExecuteChanged -= handler;
        }
        RelayCommand.Refresh();
        Assert.Empty(_posted);
    }

    [Fact]
    public void Observer_registry_does_not_keep_an_abandoned_command_and_its_subscriber_alive()
    {
        WeakReference<ObservedCommand> abandoned = RegisterTemporaryCommand();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(abandoned.TryGetTarget(out _));
        RelayCommand.Refresh();
        Assert.Empty(_posted);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference<ObservedCommand> RegisterTemporaryCommand()
    {
        var command = new RelayCommand(() => { });
        command.CanExecuteChanged += (_, _) => { };
        return new WeakReference<ObservedCommand>(command);
    }

    [Fact]
    public void Typed_commands_keep_their_parameter_contract()
    {
        int picked = 0;
        var plain = new RelayCommand<int>(value => picked = value);
        var guarded = new RelayCommand<int>(value => picked = value, value => value > 0);

        Assert.True(plain.CanExecute(null));
        Assert.False(guarded.CanExecute(null));
        Assert.False(guarded.CanExecute("1"));
        plain.Execute(null);
        guarded.Execute(-1);
        Assert.Equal(0, picked);
        guarded.Execute(1);
        Assert.Equal(1, picked);
    }

    [Fact]
    public async Task Async_command_observes_failure_and_releases_its_busy_state()
    {
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? reported = null;
        int runs = 0;
        var command = new AsyncRelayCommand(_ =>
        {
            runs++;
            return complete.Task;
        }, report: error => reported = error);
        Task executing = command.ExecuteAsync();
        Assert.False(command.CanExecute(null));
        await command.ExecuteAsync();
        Assert.Equal(1, runs);

        var failure = new IOException("test failure");
        complete.SetException(failure);
        await executing;
        Assert.Same(failure, reported);
        Assert.True(command.CanExecute(null));
    }
}
