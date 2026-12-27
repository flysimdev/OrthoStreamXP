using Avalonia.Controls;
using Avalonia.Styling;
using OrthoStreamXP.Gui;
using TrayIcon = OrthoStreamXP.Gui.TrayIcon;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class TrayIconTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Icon_shows_while_the_window_is_hidden_and_goes_when_it_is_shown_again(bool dark) => fixture.Dispatch(() =>
    {
        var seen = new List<(bool WindowVisible, bool IconShown)>();
        var window = CreateWindow(dark);
        var surface = new Surface();
        var publishedWhileVisible = new List<bool>();
        surface.Publishing = () => publishedWhileVisible.Add(window.IsVisible);
        using var tray = new TrayIcon(window, surface);
        window.Show();
        try
        {
            Record();
            tray.HideWindow();
            Record();
            surface.RaiseOpen();
            Record();
            tray.HideWindow();
            window.Show();
            Record();
        }
        finally { window.Close(); }

        Assert.Equal([(true, false), (false, true), (true, false), (true, false)], seen);
        Assert.Equal([true, true], publishedWhileVisible);

        void Record()
        {
            Assert.Equal(tray.IsShown, surface.Visible);
            seen.Add((window.IsVisible, tray.IsShown));
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Tray_open_restores_window_state_and_exit_obeys_cancel(bool dark) => fixture.Dispatch(() =>
    {
        var window = CreateWindow(dark);
        var surface = new Surface();
        using var tray = new TrayIcon(window, surface);
        window.Show();
        try
        {
            window.WindowState = WindowState.Maximized;
            tray.HideWindow();
            surface.RaiseOpen();
            Assert.True(window.IsVisible);
            Assert.Equal(WindowState.Maximized, window.WindowState);

            window.WindowState = WindowState.Minimized;
            surface.RaiseOpen();
            Assert.Equal(WindowState.Normal, window.WindowState);

            int exits = 0;
            EventHandler<WindowClosingEventArgs> cancel = (_, e) =>
            {
                exits++;
                e.Cancel = true;
            };
            window.Closing += cancel;
            tray.HideWindow();
            surface.RaiseExit();
            Assert.Equal(1, exits);
            Assert.True(window.IsVisible);
            Assert.False(surface.Visible);

            tray.Dispose();
            tray.Dispose();
            Assert.Equal(1, surface.Disposals);
            Assert.False(surface.HasSubscribers);
            surface.RaiseExit();
            surface.RaiseOpen();
            Assert.Equal(1, exits);
            window.Closing -= cancel;
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Failed_status_item_keeps_the_window_available_minimized(bool dark) => fixture.Dispatch(() =>
    {
        var window = CreateWindow(dark);
        var surface = new Surface { RefusePublish = true };
        using var tray = new TrayIcon(window, surface);
        window.Show();
        try
        {
            tray.HideWindow();
            Assert.True(window.IsVisible);
            Assert.Equal(WindowState.Minimized, window.WindowState);
            Assert.False(tray.IsShown);
            Assert.False(surface.Visible);
            surface.RaiseOpen();
            Assert.Equal(WindowState.Normal, window.WindowState);
        }
        finally { window.Close(); }
    });

    private static Window CreateWindow(bool dark) => new()
    {
        Width = 200, Height = 100, ShowActivated = false,
        RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
    };

    private sealed class Surface : ITraySurface
    {
        private bool _visible;
        public bool RefusePublish { get; init; }
        public Action? Publishing { get; set; }

        public bool Visible
        {
            get => _visible;
            set
            {
                if (value) Publishing?.Invoke();
                _visible = value && !RefusePublish;
            }
        }

        public event EventHandler? Open;
        public event EventHandler? Exit;
        public bool HasSubscribers => Open is not null || Exit is not null;
        public int Disposals { get; private set; }
        public void RaiseOpen() => Open?.Invoke(this, EventArgs.Empty);
        public void RaiseExit() => Exit?.Invoke(this, EventArgs.Empty);
        public void Dispose() => Disposals++;
    }
}
