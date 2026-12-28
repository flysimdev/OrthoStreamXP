using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using OrthoStreamXP.Gui;

namespace OrthoStreamXP.Tests;

[CollectionDefinition(nameof(HeadlessDesktop), DisableParallelization = true)]
public sealed class HeadlessDesktop : ICollectionFixture<HeadlessSession>;

public sealed class HeadlessSession : IDisposable
{
    public HeadlessUnitTestSession Session { get; } = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));

    public Task Dispatch(Action action) => Session.Dispatch(action, TestContext.Current.CancellationToken);

    public Task Dispatch(Func<Task> action) => Session.Dispatch(async () =>
    {
        await action().ConfigureAwait(true);
        return 0;
    }, TestContext.Current.CancellationToken);

    public void Dispose() => Session.Dispose();
}

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .WithInterFont()
        .With(new FontManagerOptions { DefaultFamilyName = GuiHost.InterFamily })
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
