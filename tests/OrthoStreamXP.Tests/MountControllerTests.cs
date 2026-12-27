using OrthoStreamXP.Gui;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class MountControllerTests(HeadlessSession fixture)
{
    [Fact]
    public Task Stop_requested_during_start_is_joined_and_unmounts_once() => fixture.Dispatch(async () =>
    {
        using var tree = new TempTree();
        Directory.CreateDirectory(tree.PathOf("packages/One/Earth nav data"));
        Directory.CreateDirectory(tree.PathOf("simulator/Custom Scenery"));
        tree.WriteText("settings.ini", $"""
            base-packages = {tree.PathOf("packages")}
            cache = {tree.PathOf("cache")}
            xplane = {tree.PathOf("simulator")}
            track-aircraft = off
            log-output = none
            """);
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken cancel = TestContext.Current.CancellationToken;
        var driver = new MountSessionTests.Driver
        {
            OnMount = _ =>
            {
                entered.TrySetResult();
                if (!release.Wait(TimeSpan.FromSeconds(6), cancel)) throw new TimeoutException("The mount was not released.");
            },
        };
        using var controller = new MountController(tree.PathOf("settings.ini"), () => driver);
        LogOutput previousLog = Log.ConsoleEnabled ? LogOutput.Console : LogOutput.None;
        bool detailed = Log.Detailed;
        Task startup = controller.StartAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), cancel).ConfigureAwait(true);
            Task stop = controller.StopAsync();
            Assert.Same(stop, controller.StopAsync());
            Assert.False(stop.IsCompleted);
            Assert.Equal(MountState.Starting, controller.State);

            release.Set();
            await Task.WhenAll(startup, stop).WaitAsync(TimeSpan.FromSeconds(6), cancel).ConfigureAwait(true);

            Assert.Equal(MountState.Stopped, controller.State);
            Assert.Single(driver.Detached);
            Assert.True(Assert.Single(driver.Hosts).Disposed);
        }
        finally
        {
            release.Set();
            try { await controller.StopAsync().ConfigureAwait(true); }
            finally { Log.Configure(previousLog, null, detailed); }
        }
    });
}
