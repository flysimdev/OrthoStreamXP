using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Tests;

public sealed class WindowFocusTests
{
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);
    private static readonly int Own = Environment.ProcessId;
    private const int First = int.MaxValue, Second = int.MaxValue - 1, Other = int.MaxValue - 2;

    [Fact]
    public async Task Startup_attempts_activation_only_from_our_window_and_waits_for_stable_focus()
    {
        var focus = new ScriptedFocus([new(null, Own), new(First, Own), new(First, null), new(First, Own),
            new(First, First), new(First, First), new(First, First)]);

        Assert.True(await HandOver(focus));
        Assert.Equal([First, First], focus.Activations);
        Assert.Equal([2, 4], focus.ObservationsAtActivation);
        Assert.Equal(7, focus.Observations);
    }

    [Fact]
    public async Task Replacing_the_process_and_returning_to_our_window_restart_the_settle_period()
    {
        var focus = new ScriptedFocus([new(First, First), new(First, First), new(Second, Second),
            new(Second, Own), new(Second, Second), new(Second, Second), new(Second, Second)]);

        Assert.True(await HandOver(focus));
        Assert.Equal([Second], focus.Activations);
        Assert.Equal(7, focus.Observations);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Exits_on_confirmed_disappearance_or_a_user_switch(bool switchAway)
    {
        var focus = new ScriptedFocus([new(First, Own), default,
            switchAway ? new(First, Other) : new(null, Own), new(First, Own)]);

        Assert.False(await HandOver(focus));
        Assert.Equal([First], focus.Activations);
        Assert.Equal(3, focus.Observations);
    }

    [Fact]
    public async Task Timeout_and_cancellation_do_not_report_success()
    {
        var focus = new ScriptedFocus([new(First, Own)]);
        Assert.False(await HandOver(focus));
        Assert.Equal(12, focus.Activations.Count);

        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var cancelled = new ScriptedFocus([new(null, Own)], () => cancel.Cancel());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => XPlaneWindow.HandOverAsync(
            Settle, Timeout, cancelled, new PollTime(), cancel.Token));
    }

    [Fact]
    public void Multiple_simulators_require_a_selected_installation_or_new_launch()
    {
        using var tree = new TempTree();
        string selected = tree.PathOf("Selected"), alternate = tree.PathOf("Alternate");
        var target = new SimulatorTarget(Platform.Current.Storage, path => path);
        DesktopDiscovery.ProcessSnapshot[] running = [new(new(First, DateTime.Now.AddMinutes(-5)), selected),
            new(new(Second, DateTime.Now.AddMinutes(-2)), alternate)];
        Assert.Null(target.Choose(running));
        target.Select(selected);
        Assert.Equal(First, target.Choose(running));
        target.Starting(tree.PathOf("Missing"));
        running[1] = running[1] with { Simulator = new(Second, DateTime.Now.AddSeconds(1)) };
        Assert.Equal(Second, target.Choose(running));
    }

    private static Task<bool> HandOver(ScriptedFocus focus) => XPlaneWindow.HandOverAsync(
        Settle, Timeout, focus, new PollTime(), TestContext.Current.CancellationToken);

    private sealed class ScriptedFocus(FocusState[] states, Action? onObserve = null) : IWindowFocus
    {
        public List<int> Activations { get; } = [];
        public List<int> ObservationsAtActivation { get; } = [];
        public int Observations { get; private set; }

        public FocusState Observe()
        {
            onObserve?.Invoke();
            return states[Math.Min(Observations++, states.Length - 1)];
        }

        public bool Activate(int processId)
        {
            Activations.Add(processId);
            ObservationsAtActivation.Add(Observations);
            return Activations.Count > 1;
        }
    }

    private sealed class PollTime : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _ticks += dueTime.Ticks;
            callback(state);
            return new ExpiredTimer();
        }

        private sealed class ExpiredTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => false;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
