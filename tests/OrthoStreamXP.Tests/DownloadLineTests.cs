using OrthoLifeXP.Downloads;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Tests;

/// <summary>The line under the Build tab's progress bar, and how sceneryobjects-build.exe passes the downloads' state.</summary>
public sealed class DownloadLineTests
{
    private static TimeSpan Seconds(double s) => TimeSpan.FromSeconds(s);

    [Fact]
    public void Nothing_downloaded_shows_no_line()
    {
        Assert.Equal("", new DownloadLine().Add(new DownloadState(0, 0, 0, 0, 0), Seconds(0)));
    }

    [Fact]
    public void While_sizes_are_still_unknown_the_total_is_a_least()
    {
        var line = new DownloadLine();
        line.Add(new DownloadState(10, 0, 2, 400_000_000, 0), Seconds(0));

        Assert.Equal("Downloading maps and tree heights: 1 of 10 files done, 120 MB of at least 400 MB, 12.0 MB/s",
            line.Add(new DownloadState(10, 1, 3, 400_000_000, 120_000_000), Seconds(10)));
    }

    [Fact]
    public void Once_every_size_is_known_the_time_left_is_said()
    {
        var line = new DownloadLine();
        line.Add(new DownloadState(3, 0, 3, 3_400_000_000, 1_236_000_000), Seconds(0));

        // 2.16 GB to come at 0.8 MB/s: 45 minutes.
        Assert.Equal("Downloading maps and tree heights: 1 of 3 files done, 1.24 GB of 3.40 GB, 0.8 MB/s, about 45 min left",
            line.Add(new DownloadState(3, 1, 3, 3_400_000_000, 1_240_000_000), Seconds(5)));
    }

    [Fact]
    public void The_speed_is_that_of_the_last_seconds()
    {
        var line = new DownloadLine();
        line.Add(new DownloadState(1, 0, 1, 1_000_000_000, 0), Seconds(0));
        line.Add(new DownloadState(1, 0, 1, 1_000_000_000, 500_000_000), Seconds(10));
        line.Add(new DownloadState(1, 0, 1, 1_000_000_000, 510_000_000), Seconds(20));

        // Over the last 10 s (a sample older than 5 s stays as the start of the window): 1 MB/s, not 25.5.
        Assert.Contains(", 1.0 MB/s", line.Add(new DownloadState(1, 0, 1, 1_000_000_000, 520_000_000), Seconds(30)), StringComparison.Ordinal);
    }

    [Fact]
    public void When_all_are_done_it_says_how_much_came()
    {
        Assert.Equal("Downloaded 31 files, 3.41 GB.", new DownloadLine().Add(new DownloadState(31, 31, 31, 3_400_000_000, 3_410_000_000), Seconds(3)));
    }

    [Fact]
    public void The_state_comes_back_from_the_programs_line()
    {
        var state = new DownloadState(31, 5, 12, 3_400_000_000, 1_234_567_890);

        WorkerMessage read = WorkerMessage.Parse(WorkerMessage.Downloads(state).ToLine());

        Assert.Equal(state, read.DownloadState);
        Assert.Null(WorkerMessage.Log("12 3").DownloadState);
    }
}
