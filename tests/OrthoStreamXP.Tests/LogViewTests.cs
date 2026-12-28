using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OrthoStreamXP.Gui;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class LogViewTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData(false, KeyModifiers.Control)]
    [InlineData(true, KeyModifiers.Control)]
    [InlineData(false, KeyModifiers.Meta)]
    [InlineData(true, KeyModifiers.Meta)]
    public Task Copy_matches_the_top_level_gestures_and_preserves_selected_text(bool dark, KeyModifiers modifier) => fixture.Dispatch(async () =>
    {
        using var model = new LogViewModel(startTimer: false);
        var copies = new List<string>();
        bool fail = false, hasGestures = true;
        int attempts = 0, completed = 0;
        Window? target = null;
        async Task Write(TopLevel root, string text)
        {
            target = Assert.IsType<Window>(root);
            attempts++;
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
            completed++;
            if (fail) throw new InvalidOperationException("Test clipboard unavailable");
            copies.Add(text);
        }
        var page = new LogView(_ => hasGestures ? [new KeyGesture(Key.C, modifier)] : null, Write) { DataContext = model };
        var window = ControlRendering.Show(page, dark, 1000, 560);
        try
        {
            var list = page.FindControl<ListBox>("Lines")!;
            var search = page.FindControl<TextBox>("SearchBox")!;
            Problem("WARNING", "First line\ncontinued");
            Problem("ERROR", "Second line");
            model.Drain();
            Flush(window);
            Assert.False(Press(list, modifier));
            Assert.Empty(copies);

            Click(window, list.ContainerFromIndex(0)!, RawInputModifiers.None);
            Click(window, list.ContainerFromIndex(1)!, RawInputModifiers.Shift);
            Assert.Equal(2, list.SelectedItems!.Count);
            Assert.False(Press(list, modifier | KeyModifiers.Alt));
            Press(search, modifier);
            Assert.Equal(0, attempts);

            string expected = $"12:00:01 WARNING First line\ncontinued{Environment.NewLine}12:00:01 ERROR Second line";
            Assert.True(Press(list, modifier));
            await Until(() => completed == 1).ConfigureAwait(true);
            Assert.Equal(expected, Assert.Single(copies));
            Assert.Same(window, target);

            fail = true;
            Assert.True(Press(list, modifier));
            await Until(() => completed == 2).ConfigureAwait(true);
            Assert.Single(copies);
            Assert.Equal(2, attempts);

            hasGestures = false;
            Assert.False(Press(list, modifier));
            hasGestures = true;
            fail = false;
            window.Content = null;
            window.Content = page;
            Flush(window);
            list.SelectedIndex = 1;
            Assert.True(Press(list, modifier));
            await Until(() => completed == 3).ConfigureAwait(true);
            Assert.Equal(2, copies.Count);
            Assert.Equal("12:00:01 ERROR Second line", copies[^1]);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Batches_follow_the_last_visible_index_and_reattachment_rebinds_the_model(bool dark) => fixture.Dispatch(async () =>
    {
        using var model = new LogViewModel(startTimer: false);
        var page = new LogView { DataContext = model };
        var window = ControlRendering.Show(page, dark, 1000, 500);
        try
        {
            var list = page.FindControl<ListBox>("Lines")!;
            var search = page.FindControl<TextBox>("SearchBox")!;
            const string nothing = "Nothing yet. The main steps appear here once you start OrthoStreamXP on the Home page.";
            var empty = page.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Text == nothing);
            Assert.True(empty.IsEffectivelyVisible);

            Log.StepSink?.Invoke("Ready");
            Problem("WARNING", "Something happened");
            Problem("ERROR", "Something failed");
            model.Drain();
            Flush(window);
            AssertGlyph(window, list, 0, Icons.CheckMark, "AccentFillColorDefaultBrush");
            AssertGlyph(window, list, 1, Icons.Warning, "SystemFillColorCautionBrush");
            AssertGlyph(window, list, 2, Icons.ErrorBadge, "SystemFillColorCriticalBrush");

            for (int i = 0; i < 90; i++) Log.StepSink?.Invoke($"Batch line {i}");
            Problem("WARNING", "Duplicate");
            Problem("WARNING", "Duplicate");
            model.Drain();
            Flush(window);
            AssertLastVisible(list, model.View);
            AssertGlyph(window, list, list.ItemCount - 1, Icons.Warning, "SystemFillColorCautionBrush");
            Assert.False(empty.IsEffectivelyVisible);
            Assert.True(search.Focus());
            window.KeyTextInput("nothing matches");
            await Until(() => model.Search == "nothing matches").ConfigureAwait(true);
            Assert.Empty(list.Items);
            Assert.False(empty.IsEffectivelyVisible);

            search.SelectAll();
            window.KeyTextInput("Duplicate");
            await Until(() => model.Search == "Duplicate").ConfigureAwait(true);
            Assert.Equal(2, list.ItemCount);
            int removed = 0;
            void WhenChanged(object? sender, EventArgs args) => removed++;
            model.LinesAdded += WhenChanged;
            try
            {
                using var replacement = new LogViewModel(startTimer: false);
                page.DataContext = null;
                page.DataContext = replacement;
                Problem("ERROR", "Replacement");
                model.Drain();
                replacement.Drain();
                Flush(window);
                Assert.Equal(1, removed);
                Assert.Same(replacement.View, list.ItemsSource);
                Assert.Equal("Replacement", Assert.IsType<LogLine>(Assert.Single(list.Items)).Text);

                window.Content = null;
                for (int i = 0; i < 90; i++) Log.StepSink?.Invoke($"Detached batch {i}");
                replacement.Drain();
                window.Content = page;
                Flush(window);
                AssertLastVisible(list, replacement.View);
                AssertGlyph(window, list, list.ItemCount - 1, Icons.CheckMark, "AccentFillColorDefaultBrush");
                using var frame = ControlRendering.Render(page);
                Assert.True(frame.Width > 0);
            }
            finally { model.LinesAdded -= WhenChanged; }
        }
        finally { window.Close(); }
    });

    private static void AssertGlyph(Window window, ListBox list, int index, string glyph, string brush)
    {
        var row = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(index));
        var icon = row.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Classes.Contains("LogLevel"));
        Assert.Equal(glyph, icon.Text);
        Assert.True(window.TryFindResource(brush, window.ActualThemeVariant, out object? value));
        Assert.Equal(((ISolidColorBrush)value!).Color, ((ISolidColorBrush)icon.Foreground!).Color);
        Assert.Equal(new Thickness(12, 1), row.Padding);
    }

    private static void AssertLastVisible(ListBox list, ReadOnlyObservableCollection<LogLine> lines)
    {
        var row = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(lines.Count - 1));
        Assert.Same(lines[^1], row.Content);
        var viewport = row.FindAncestorOfType<ScrollContentPresenter>()!;
        var top = row.TranslatePoint(default, viewport)!.Value;
        Assert.InRange(top.Y + row.Bounds.Height, 0, viewport.Bounds.Height + 0.5);
    }

    private static void Problem(string level, string text) => Log.Sink?.Invoke($"2026-10-25 12:00:01,000 {level} {text}");

    private static bool Press(InputElement target, KeyModifiers modifier, Key key = Key.C)
    {
        var args = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifier };
        target.RaiseEvent(args);
        return args.Handled;
    }

    private static void Click(Window window, Control control, RawInputModifiers modifiers)
    {
        Point point = control.TranslatePoint(new Point(60, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left, modifiers);
        window.MouseUp(point, MouseButton.Left, modifiers);
    }

    private static void Flush(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static async Task Until(Func<bool> ready)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        while (!ready())
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background, timeout.Token);
    }
}
