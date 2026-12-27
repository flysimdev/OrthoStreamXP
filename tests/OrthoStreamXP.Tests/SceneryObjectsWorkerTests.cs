using OrthoLifeXP.Overture;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Tests;

/// <summary>
/// sceneryobjects-build.exe, the process the Build tab's world objects are built in: the lines it writes, the command line it is given, and the
/// real program run from here (without a build: no X-Plane, no downloads).
/// </summary>
public sealed class SceneryObjectsWorkerTests : IDisposable
{
    private readonly TempTree _tree = new();

    public void Dispose() => _tree.Dispose();

    private static SceneryObjectsWorker Worker => new(Path.Join(AppContext.BaseDirectory, SceneryObjectsWorker.FileName));

    private SceneryObjectsRequest Request(params string[] tiles) =>
        new(_tree.PathOf("no X-Plane"), _tree.PathOf("Custom Scenery"), _tree.PathOf("downloads"), 2, NewerMap: false, tiles);

    [Fact]
    public void A_message_comes_back_as_it_was_written_with_its_text_on_one_line()
    {
        var message = new WorkerMessage(WorkerMessageKind.Failed, "+51+017", "Geofabrik\r\nanswered\t404");

        WorkerMessage read = WorkerMessage.Parse(message.ToLine());

        Assert.Equal(message with { Text = "Geofabrik answered 404" }, read);
        Assert.DoesNotContain('\n', message.ToLine());
    }

    [Theory]
    [InlineData("Unhandled exception. System.Exception: boom")]
    [InlineData("Nonsense\t+51+017\ttext")]
    public void Any_other_line_is_one_for_the_log(string line)
    {
        Assert.Equal(WorkerMessage.Log(line), WorkerMessage.Parse(line));
    }

    [Fact]
    public void The_request_is_the_programs_command_line()
    {
        var request = new SceneryObjectsRequest(@"C:\X-Plane 12", @"C:\X-Plane 12\Custom Scenery", @"D:\dl", 3, NewerMap: true, ["+51+017", "+51+016"]);

        Assert.Equal(["--xplane", @"C:\X-Plane 12", "--out", @"C:\X-Plane 12\Custom Scenery", "--downloads", @"D:\dl", "--canopy-level", "3",
            "--newer-map", "+51+017", "+51+016"], request.Arguments);
        Assert.DoesNotContain("--newer-map", (request with { NewerMap = false }).Arguments);
        Assert.DoesNotContain("--rebuild", request.Arguments);
        Assert.DoesNotContain("--lamps-everywhere", request.Arguments);
        Assert.Equal(["--newer-map", "--lamps-everywhere", "+51+017", "+51+016"], (request with { LampsEverywhere = true }).Arguments.Skip(8));
        Assert.DoesNotContain("--more-buildings", request.Arguments);
        Assert.Equal(["--newer-map", "--more-buildings", "Medium", "+51+017", "+51+016"], (request with { MoreBuildings = MoreBuildings.Medium }).Arguments.Skip(8));
        Assert.Equal(["--newer-map", "--rebuild", "+51+017", "+51+016"], (request with { Rebuild = true }).Arguments.Skip(8));
    }

    [Fact]
    public void Tiles_on_another_ground_are_named_with_its_package()
    {
        var request = new SceneryObjectsRequest(@"C:\X-Plane 12", @"C:\out", @"D:\dl", 2, NewerMap: false, ["+51+017", "+51+018", "+30-090"])
        {
            Meshes = [(@"D:\My Scenery\OrthoGlobal_Europe_XP", ["+51+017", "+51+018"])],
        };

        Assert.Equal(["--mesh", @"D:\My Scenery\OrthoGlobal_Europe_XP=+51+017,+51+018", "+51+017", "+51+018", "+30-090"], request.Arguments.Skip(8));
    }

    [Fact]
    public void The_maps_water_is_asked_for_by_its_folder()
    {
        var request = new WaterRequest(@"D:\dl\water", @"D:\dl", NewerMap: true, ["+51+017"]);

        Assert.Equal(["--water", @"D:\dl\water", "--downloads", @"D:\dl", "--newer-map", "+51+017"], request.Arguments);
        Assert.DoesNotContain("--newer-map", (request with { NewerMap = false }).Arguments);
    }

    [Fact]
    public async Task A_missing_program_says_so()
    {
        var worker = new SceneryObjectsWorker(_tree.PathOf(SceneryObjectsWorker.FileName));

        var error = await Assert.ThrowsAsync<FileNotFoundException>(() => worker.RunAsync(Request("+51+017"), new Progress<WorkerMessage>(), TestContext.Current.CancellationToken));
        Assert.Contains("install OrthoStreamXP again", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_program_is_beside_the_tests_with_the_engines_memory_settings()
    {
        string program = Path.Join(AppContext.BaseDirectory, SceneryObjectsWorker.FileName);
        Assert.True(File.Exists(program), program);
        // One file: its runtime settings are inside it, not in a sceneryobjects-build.runtimeconfig.json beside it.
        Assert.False(File.Exists(Path.ChangeExtension(program, ".runtimeconfig.json")));
        string text = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(program));
        Assert.Contains("\"System.GC.Server\": true", text, StringComparison.Ordinal);
        Assert.Contains("\"System.GC.LOHThreshold\": 16777216", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_keeps_it_from_starting_comes_back_as_its_message()
    {
        var error = await Assert.ThrowsAsync<IOException>(() => Worker.RunAsync(Request("north"), new Progress<WorkerMessage>(), TestContext.Current.CancellationToken));

        Assert.Contains("north is not a tile", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(MoreBuildings.Low)]
    [InlineData(MoreBuildings.Medium)]
    [InlineData(MoreBuildings.High)]
    public async Task The_program_knows_every_level_of_added_buildings(MoreBuildings level)
    {
        // It reads its arguments in order: the tile after the level is the first it does not know.
        var error = await Assert.ThrowsAsync<IOException>(() => Worker.RunAsync(Request("north") with { MoreBuildings = level }, new Progress<WorkerMessage>(), TestContext.Current.CancellationToken));

        Assert.Contains("north is not a tile", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stopped_it_ends_and_says_so()
    {
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Worker.RunAsync(Request("+51+017"), new Progress<WorkerMessage>(), stop.Token));
    }
}
