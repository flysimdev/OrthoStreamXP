using Avalonia.Controls;
using Avalonia.Interactivity;
using OrthoStreamXP.Gui;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class DesktopSurfaceTests(HeadlessSession fixture)
{
    [Fact]
    public Task Tray_menu_open_exit_and_visibility_follow_the_owner() => fixture.Dispatch(() =>
    {
        var owner = new Window();
        var surface = new TestTraySurface();
        using var tray = new OrthoStreamXP.Gui.TrayIcon(owner, surface);
        owner.Show();
        try
        {
            tray.HideWindow();
            Assert.False(owner.IsVisible);
            Assert.True(tray.IsShown);
            surface.Activate(open: true);
            Assert.True(owner.IsVisible);
            Assert.False(surface.Visible);

            tray.HideWindow();
            owner.Show();
            Assert.False(tray.IsShown);

            owner.WindowState = WindowState.Minimized;
            tray.ShowWindow();
            Assert.Equal(WindowState.Normal, owner.WindowState);

            tray.HideWindow();
            EventHandler<WindowClosingEventArgs> refuse = (_, e) => e.Cancel = true;
            owner.Closing += refuse;
            surface.Activate(open: false);
            owner.Closing -= refuse;
            Assert.True(owner.IsVisible);
            Assert.False(tray.IsShown);

            tray.Dispose();
            tray.Dispose();
            Assert.Equal(1, surface.Disposals);
            Assert.False(surface.Visible);
        }
        finally
        {
            owner.Close();
        }
    });

    [Fact]
    public Task A_missing_tray_keeps_the_window_restorable() => fixture.Dispatch(() =>
    {
        var owner = new Window();
        using var tray = new OrthoStreamXP.Gui.TrayIcon(owner, null);
        owner.Show();
        try
        {
            tray.HideWindow();
            Assert.True(owner.IsVisible);
            Assert.False(tray.IsShown);
            Assert.Equal(WindowState.Minimized, owner.WindowState);
        }
        finally
        {
            owner.Close();
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Destructive_confirmation_defaults_to_cancel_and_returns_the_choice(bool accept) => fixture.Dispatch(async () =>
    {
        var owner = new Window();
        owner.Show();
        try
        {
            var dialog = new MessageDialog(new MessageDialogModel("OrthoStreamXP", "Stop streaming?", Severity.Warning, true));
            Task<bool> result = dialog.ShowDialog<bool>(owner);
            var cancel = dialog.FindControl<Button>("CancelButton");
            var ok = dialog.FindControl<Button>("AcceptButton");
            Assert.True(cancel?.IsDefault);
            Assert.False(ok?.IsDefault);
            (accept ? ok : cancel)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(accept, await result.ConfigureAwait(true));
        }
        finally
        {
            owner.Close();
        }
    });

    [Fact]
    public Task Closing_update_notes_does_not_confirm_an_update() => fixture.Dispatch(async () =>
    {
        var owner = new Window();
        owner.Show();
        try
        {
            var offer = UpdateOffer.ForApp("1.2.3", "1.1.0", "# Heading\n\n- A **change**");
            var dialog = new UpdateDialog(offer);
            Task<bool> result = dialog.ShowDialog<bool>(owner);
            Assert.Equal(offer.Title, dialog.Title);
            Assert.Equal(2, dialog.FindControl<StackPanel>("NotesPanel")!.Children.Count);
            Assert.True(dialog.FindControl<Button>("ConfirmButton")?.IsDefault);
            dialog.Close();
            Assert.False(await result.ConfigureAwait(true));
        }
        finally
        {
            owner.Close();
        }
    });

    private sealed class TestTraySurface : ITraySurface
    {
        public bool Visible { get; set; }
        public int Disposals { get; private set; }
        public event EventHandler? Open;
        public event EventHandler? Exit;

        public void Activate(bool open) => (open ? Open : Exit)?.Invoke(this, EventArgs.Empty);
        public void Dispose() => Disposals++;
    }
}
