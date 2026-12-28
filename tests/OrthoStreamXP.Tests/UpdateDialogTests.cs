using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OrthoStreamXP.Gui;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class UpdateDialogTests(HeadlessSession fixture)
{
    private const string Notes = "## What's new\n\n- **Feature.** What it does.\n\nA paragraph.";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task App_update_formats_notes_opens_the_release_link_and_confirms_with_enter(bool dark) => fixture.Dispatch(async () =>
    {
        var owner = ControlRendering.Show(new Border(), dark, 1000, 900);
        var offer = UpdateOffer.ForApp("9.9.9", "1.0.0", Notes);
        var links = new List<string>();
        var dialog = new UpdateDialog(offer, links.Add) { RequestedThemeVariant = owner.RequestedThemeVariant };
        try
        {
            Task<bool> result = dialog.ShowDialog<bool>(owner);
            Flush(dialog);
            Assert.Equal(owner.ActualThemeVariant, dialog.ActualThemeVariant);
            Assert.Same(owner, dialog.Owner);
            Assert.Equal(new Size(600, 560), dialog.ClientSize);
            Assert.Equal(440d, dialog.MinWidth);
            Assert.Equal(340d, dialog.MinHeight);
            Assert.Equal(WindowStartupLocation.CenterOwner, dialog.WindowStartupLocation);
            Assert.False(dialog.ShowInTaskbar);
            Assert.Equal("Update OrthoStreamXP", dialog.Title);
            Assert.Equal(offer.Heading, dialog.FindControl<TextBlock>("Heading")!.Text);
            Assert.Equal(offer.Intro, dialog.FindControl<TextBlock>("Intro")!.Text);
            Assert.False(dialog.FindControl<TextBlock>("NoNotes")!.IsEffectivelyVisible);

            var notes = dialog.FindControl<StackPanel>("NotesPanel")!;
            Assert.Collection(notes.Children,
                child =>
                {
                    var heading = Assert.IsType<TextBlock>(child);
                    Assert.Equal("What's new", Assert.IsType<Run>(Assert.Single(heading.Inlines!)).Text);
                    Assert.Equal(16, heading.FontSize);
                    Assert.Equal(FontWeight.SemiBold, heading.FontWeight);
                    Assert.Equal(new Thickness(0, 0, 0, 2), heading.Margin);
                    Assert.True(heading.IsEffectivelyVisible);
                },
                child =>
                {
                    var row = Assert.IsType<DockPanel>(child);
                    Assert.Equal(new Thickness(4, 6, 0, 0), row.Margin);
                    var dot = Assert.IsType<TextBlock>(row.Children[0]);
                    Assert.Equal("•", dot.Text);
                    Assert.Equal(new Thickness(0, 0, 10, 0), dot.Margin);
                    var bullet = Assert.IsType<TextBlock>(row.Children[1]);
                    Assert.Equal(TextWrapping.Wrap, bullet.TextWrapping);
                    Assert.Collection(bullet.Inlines!,
                        inline => AssertSpan(inline, "Feature.", FontWeight.SemiBold),
                        inline => AssertSpan(inline, " What it does.", FontWeight.Normal));
                },
                child =>
                {
                    var paragraph = Assert.IsType<TextBlock>(child);
                    AssertSpan(Assert.Single(paragraph.Inlines!), "A paragraph.", FontWeight.Normal);
                    Assert.Equal(new Thickness(0, 8, 0, 0), paragraph.Margin);
                });

            var link = dialog.FindControl<Button>("ReleasePageLink")!;
            Assert.True(link.IsEffectivelyVisible);
            Assert.Equal(offer.ReleasePage, ToolTip.GetTip(link));
            link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(offer.ReleasePage, Assert.Single(links));
            Assert.True(dialog.IsVisible);
            Assert.False(result.IsCompleted);

            var confirm = dialog.FindControl<Button>("ConfirmButton")!;
            Assert.True(confirm.IsDefault);
            Assert.Equal("Update and restart", confirm.Content);
            using var frame = ControlRendering.Render(Assert.IsType<Grid>(dialog.Content));
            Assert.True(frame.Width > 0);

            Press(dialog, Key.Enter);
            Assert.True(await result.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken).ConfigureAwait(true));
        }
        finally
        {
            dialog.Close();
            owner.Close();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task App_update_shows_fallback_and_not_now_closes_with_false(bool dark) => fixture.Dispatch(async () =>
    {
        var owner = ControlRendering.Show(new Border(), dark, 1000, 900);
        var dialog = new UpdateDialog(UpdateOffer.ForApp("9.9.9", "1.0.0", null)) { RequestedThemeVariant = owner.RequestedThemeVariant };
        try
        {
            Task<bool> result = dialog.ShowDialog<bool>(owner);
            Flush(dialog);
            Assert.Equal(owner.ActualThemeVariant, dialog.ActualThemeVariant);
            var fallback = dialog.FindControl<TextBlock>("NoNotes")!;
            Assert.True(fallback.IsEffectivelyVisible);
            Assert.Contains("no release notes", fallback.Text, StringComparison.Ordinal);
            Assert.Empty(dialog.FindControl<StackPanel>("NotesPanel")!.Children);
            Assert.True(fallback.TryFindResource("TextFillColorSecondaryBrush", dialog.ActualThemeVariant, out object? secondary));
            Assert.Equal(((ISolidColorBrush)secondary!).Color, ((ISolidColorBrush)fallback.Foreground!).Color);
            var cancel = dialog.FindControl<Button>("CancelButton")!;
            Assert.True(cancel.IsCancel);
            cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(await result.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken).ConfigureAwait(true));
        }
        finally
        {
            dialog.Close();
            owner.Close();
        }
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task Addon_offers_scroll_at_minimum_size_and_dismiss_without_installing(bool dark, bool escape) => fixture.Dispatch(async () =>
    {
        var owner = ControlRendering.Show(new Border(), dark, 1000, 900);
        string longNotes = string.Join("\n\n", Enumerable.Repeat(Notes, 25));
        var addon = new Addon("p", AddonKind.Plugin, "Test plugin", "", "example/p", "Plugin", null, null);
        var release = new AddonRelease("v2", new MeshAsset("p.zip", "https://example.test/p.zip", 1000), longNotes);
        var offer = UpdateOffer.ForAddon(addon, new InstalledAddon("v1"), release);
        var dialog = new UpdateDialog(offer) { Width = 440, Height = 340, RequestedThemeVariant = owner.RequestedThemeVariant };
        try
        {
            Task<bool> result = dialog.ShowDialog<bool>(owner);
            Flush(dialog);
            Assert.Equal(owner.ActualThemeVariant, dialog.ActualThemeVariant);
            Assert.Same(owner, dialog.Owner);
            Assert.Equal(new Size(440, 340), dialog.ClientSize);
            Assert.Equal("Update Test plugin", dialog.Title);
            Assert.Equal("Test plugin v2 is available", dialog.FindControl<TextBlock>("Heading")!.Text);
            Assert.Equal("Update", dialog.FindControl<Button>("ConfirmButton")!.Content);
            var notes = dialog.FindControl<ScrollViewer>("NotesScroller")!;
            Assert.InRange(notes.Viewport.Height, 1, 340);
            Assert.True(notes.Extent.Height > notes.Viewport.Height);
            notes.LineDown();
            Flush(dialog);
            Assert.True(notes.Offset.Y > 0);
            var viewport = notes.GetVisualDescendants().OfType<ScrollContentPresenter>().First(p => p.TemplatedParent == notes);
            Assert.True(viewport.Bounds.Height < notes.Extent.Height);
            Assert.False(dialog.FindControl<TextBlock>("NoNotes")!.IsEffectivelyVisible);

            if (escape) Press(dialog, Key.Escape);
            else dialog.Close();
            Assert.False(await result.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken).ConfigureAwait(true));
        }
        finally
        {
            dialog.Close();
            owner.Close();
        }
    });

    private static void AssertSpan(Inline inline, string text, FontWeight weight)
    {
        var run = Assert.IsType<Run>(inline);
        Assert.Equal(text, run.Text);
        Assert.Equal(weight, run.FontWeight);
    }

    private static void Press(Window window, Key key)
    {
        window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, "");
        if (window.IsVisible) window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, "");
    }

    private static void Flush(Window dialog)
    {
        Dispatcher.UIThread.RunJobs();
        dialog.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        dialog.UpdateLayout();
    }
}
