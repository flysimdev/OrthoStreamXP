using Avalonia.Controls;
using OrthoStreamXP.Gui;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class TrayIconTests(HeadlessSession fixture)
{
    [Fact]
    public Task Icon_shows_while_the_window_is_hidden_and_goes_when_it_is_shown_again() => fixture.Dispatch(() =>
    {
        var seen = new List<(bool WindowVisible, bool IconShown)>();
        var window = new Window { Width = 200, Height = 100, ShowActivated = false };
        using var tray = new OrthoStreamXP.Gui.TrayIcon(window, new Surface());
        window.Show();
        try
        {
            seen.Add((window.IsVisible, tray.IsShown));
            tray.HideWindow();
            seen.Add((window.IsVisible, tray.IsShown));
            tray.ShowWindow();
            seen.Add((window.IsVisible, tray.IsShown));
            tray.HideWindow();
            window.Show();
            seen.Add((window.IsVisible, tray.IsShown));
        }
        finally { window.Close(); }

        Assert.Equal([(true, false), (false, true), (true, false), (true, false)], seen);
    });

    private sealed class Surface : ITraySurface
    {
        public bool Visible { get; set; }
        public event EventHandler? Open { add { } remove { } }
        public event EventHandler? Exit { add { } remove { } }
        public void Dispose() { }
    }
}
