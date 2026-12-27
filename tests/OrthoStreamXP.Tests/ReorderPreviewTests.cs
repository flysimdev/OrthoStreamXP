using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using OrthoStreamXP.Gui;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class ReorderPreviewTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Uneven_rows_keep_original_gaps_while_sliding_and_restore_after_cancel(bool dark) => fixture.Dispatch(async () =>
    {
        var original = new TranslateTransform(2, 0);
        var rows = new Border[]
        {
            new() { Height = 40, Background = Brushes.Red },
            new() { Height = 60, Background = Brushes.Green, Opacity = 0.8, RenderTransform = original },
            new() { Height = 80, Background = Brushes.Blue },
        };
        var list = new ItemsControl
        {
            ItemsSource = rows,
            ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel()),
        };
        var window = ControlRendering.Show(list, dark, 420, 360);
        try
        {
            Control[] containers = Enumerable.Range(0, rows.Length).Select(i => list.ContainerFromIndex(i)!).ToArray();
            Rect[] slots = containers.Select(row => row.Bounds).ToArray();
            Assert.Equal(new double[] { 40, 60, 80 }, slots.Select(slot => slot.Height));
            var preview = new ReorderPreview(list, 1);
            double originalOpacity = ReferenceEquals(containers[1], rows[1]) ? 0.8 : 1;
            ITransform? originalTransform = ReferenceEquals(containers[1], rows[1]) ? original : null;
            Assert.Equal(0.25, containers[1].Opacity);
            CheckGaps();
            var before = Assert.IsType<TranslateTransform>(containers[0].RenderTransform);
            var source = Assert.IsType<TranslateTransform>(containers[1].RenderTransform);
            var after = Assert.IsType<TranslateTransform>(containers[2].RenderTransform);
            var transition = Assert.IsType<DoubleTransition>(Assert.Single(source.Transitions!));
            Assert.Equal(TimeSpan.FromMilliseconds(160), transition.Duration);
            Assert.Equal(0.875, transition.Easing.Ease(80 / transition.Duration.TotalMilliseconds), 8);

            preview.Show(1);
            Assert.Equal(0, source.Y);
            preview.Show(2);
            Assert.Equal(0, source.Y);

            preview.Show(0);
            await When(before, () => before.Y > 0 && before.Y < 60, TranslateTransform.YProperty);
            CheckGaps();
            Assert.Equal(slots, containers.Select(row => row.Bounds));
            await When(before, () => before.Y == 60, TranslateTransform.YProperty);
            await When(source, () => source.Y == -40, TranslateTransform.YProperty);
            Assert.Equal(0, after.Y);

            preview.Show(3);
            await When(after, () => after.Y < 0 && after.Y > -60, TranslateTransform.YProperty);
            double displayed = source.Y;
            preview.Show(null);
            Assert.Equal(displayed, source.Y, 8);
            await When(source, () => source.Y == 0, TranslateTransform.YProperty);
            await When(after, () => after.Y == 0, TranslateTransform.YProperty);

            preview.Show(3);
            await When(source, () => source.Y == 80, TranslateTransform.YProperty);
            Assert.Equal(-60, after.Y);
            Assert.Equal(slots, containers.Select(row => row.Bounds));
            using var frame = ControlRendering.Render(list);
            Assert.True(frame.GetPixel(15, 43).Blue > 180);
            preview.Reset(animate: true);
            Assert.Equal(originalOpacity, containers[1].Opacity);
            Assert.Same(source, containers[1].RenderTransform);
            await When(containers[1], () => containers[1].RenderTransform == originalTransform, Visual.RenderTransformProperty);
            Assert.Same(originalTransform, containers[1].RenderTransform);
            CheckGaps();

            var next = new ReorderPreview(list, 1);
            next.Show(3);
            next.Reset(animate: false);
            Assert.Same(originalTransform, containers[1].RenderTransform);
            Assert.Equal(originalOpacity, containers[1].Opacity);
            Assert.Equal(slots, containers.Select(row => row.Bounds));

            void CheckGaps()
            {
                Assert.Equal(0, preview.InsertIndex(new Point(0, 19.99)));
                Assert.Equal(1, preview.InsertIndex(new Point(0, 20)));
                Assert.Equal(2, preview.InsertIndex(new Point(0, 70)));
                Assert.Equal(3, preview.InsertIndex(new Point(0, 140)));
            }
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task Rejects_unrealized_items_without_mutating_them() => fixture.Dispatch(() =>
    {
        var list = new ItemsControl { ItemsSource = new[] { "one", "two" } };
        Assert.Throws<InvalidOperationException>(() => new ReorderPreview(list, 0));
    });

    private static async Task When(AvaloniaObject source, Func<bool> predicate, AvaloniaProperty property)
    {
        if (predicate()) return;
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.PropertyChanged += OnChanged;
        try
        {
            await completed.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        }
        finally
        {
            source.PropertyChanged -= OnChanged;
        }

        void OnChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == property && predicate()) completed.TrySetResult();
        }
    }
}
