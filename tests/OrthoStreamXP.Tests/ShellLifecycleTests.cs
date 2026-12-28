using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using OrthoStreamXP.Gui;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class ShellLifecycleTests(HeadlessSession fixture)
{
    [Fact]
    public Task Activation_coalesces_before_open_and_restores_a_hidden_or_minimized_window() => fixture.Dispatch(async () =>
    {
        var window = new Window { Width = 240, Height = 120 };
        using var tray = new OrthoStreamXP.Gui.TrayIcon(window, new TestStatusItem());
        var requests = new ActivationRequests(action => Dispatcher.UIThread.Post(action, DispatcherPriority.Background));
        int activations = 0;
        await Task.Run(() =>
        {
            requests.Request();
            requests.Request();
        }, TestContext.Current.CancellationToken).ConfigureAwait(true);
        window.Show();
        try
        {
            Assert.Equal(0, activations);
            requests.Opened(() =>
            {
                activations++;
                tray.ShowWindow();
            });
            Assert.Equal(1, activations);

            tray.HideWindow();
            Assert.True(tray.IsShown);
            requests.Request();
            requests.Request();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.True(window.IsVisible);
            Assert.False(tray.IsShown);
            Assert.Equal(2, activations);

            window.WindowState = WindowState.Minimized;
            requests.Request();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Equal(WindowState.Normal, window.WindowState);

            requests.Stop();
            requests.Request();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Equal(3, activations);
        }
        finally
        {
            requests.Stop();
            window.Close();
        }
    });

    [Fact]
    public Task A_bound_button_rechecks_its_command_without_a_user_input_event() => fixture.Dispatch(async () =>
    {
        var previous = ObservedCommand.PostToUi;
        ObservedCommand.PostToUi = action =>
        {
            Dispatcher.UIThread.Post(action, DispatcherPriority.Background);
            return true;
        };
        bool canRun = false;
        var button = new Button { Command = new RelayCommand(() => { }, () => canRun) };
        var window = new Window { Width = 200, Height = 100, Content = button };
        window.Show();
        try
        {
            Assert.False(button.IsEffectivelyEnabled);
            canRun = true;
            await Task.Run(RelayCommand.Refresh, TestContext.Current.CancellationToken).ConfigureAwait(true);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.True(button.IsEffectivelyEnabled);
            canRun = false;
            RelayCommand.Refresh();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.False(button.IsEffectivelyEnabled);
        }
        finally
        {
            button.Command = null;
            window.Close();
            ObservedCommand.PostToUi = previous;
        }
    });

    [Fact]
    public Task Bundled_window_and_status_assets_resolve_without_the_current_directory() => fixture.Dispatch(() =>
    {
        using var ico = AssetLoader.Open(new Uri("avares://orthostreamxp/orthostreamxp.ico"));
        using var frames = new BinaryReader(ico);
        Assert.Equal(0, frames.ReadUInt16());
        Assert.Equal(1, frames.ReadUInt16());
        int count = frames.ReadUInt16();
        var sizes = new HashSet<int>();
        for (int i = 0; i < count; i++)
        {
            int width = frames.ReadByte(), height = frames.ReadByte();
            Assert.Equal(width, height);
            sizes.Add(width == 0 ? 256 : width);
            frames.BaseStream.Position += 14;
        }
        Assert.True(sizes.IsSupersetOf([16, 20, 24, 32, 40, 48, 64, 256]));
        foreach (string colour in new[] { "light", "dark" })
        foreach (int size in new[] { 18, 36 })
        {
            using var stream = AssetLoader.Open(new Uri($"avares://orthostreamxp/Gui/Assets/Tray/{colour}-{size}.png"));
            using var bitmap = new Bitmap(stream);
            Assert.Equal(new PixelSize(size, size), bitmap.PixelSize);
        }
        Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(new FontFamily("fonts:Inter#Inter")), out IGlyphTypeface? inter));
        Assert.Contains("Inter", inter!.FamilyName, StringComparison.Ordinal);
    });

    private sealed class TestStatusItem : ITraySurface
    {
        public bool Visible { get; set; }
        public event EventHandler? Open { add { } remove { } }
        public event EventHandler? Exit { add { } remove { } }
        public void Dispose() { }
    }
}
