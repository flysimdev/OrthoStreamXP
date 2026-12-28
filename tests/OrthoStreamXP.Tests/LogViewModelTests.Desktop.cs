using OrthoStreamXP.Gui;

namespace OrthoStreamXP.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LogWindowTests
{
    public const string Name = "Log window";
}

[Collection(LogWindowTests.Name)]
public sealed class LogViewModelTests
{
    [Fact]
    public void A_drain_preserves_matching_duplicates_and_notifies_once_after_eviction()
    {
        using var model = new LogViewModel(startTimer: false) { Search = "Keep" };
        var view = model.View;
        int notifications = 0;
        model.LinesAdded += (_, _) =>
        {
            Assert.Equal(2000, model.Lines.Count);
            Assert.Single(view);
            Assert.Same(model.Lines[^1], view[0]);
            notifications++;
        };

        Log.StepSink?.Invoke("Keep this");
        for (int i = 0; i < 1999; i++) Log.StepSink?.Invoke("Other");
        Log.StepSink?.Invoke("Keep this");
        model.Drain();
        model.Drain();

        Assert.Equal(1, notifications);
        Assert.Equal("Keep this", Assert.Single(view).Text);
        model.Search = "OTHER";
        Assert.Same(view, model.View);
        Assert.Equal(1999, view.Count);
    }

    [Fact]
    public void Only_problem_log_lines_arrive_alongside_steps()
    {
        using var model = new LogViewModel(startTimer: false);
        Log.Sink?.Invoke("2026-10-25 12:00:00,000 INFO Ordinary");
        Log.Sink?.Invoke("2026-10-25 12:00:01,000 WARNING Something happened");
        Log.StepSink?.Invoke("Started");
        model.Drain();

        Assert.Collection(model.View,
            line => Assert.True(line.IsProblem),
            line => Assert.Equal("Started", line.Text));
    }
}
