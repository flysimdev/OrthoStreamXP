using System.Text;

namespace OrthoStreamXP.Tests;

[Collection(nameof(AtomicStorage))]
public sealed class AtomicFileTests : IDisposable
{
    private readonly TempTree _tree = new();

    public static bool IsUnix => !OperatingSystem.IsWindows();

    [Fact]
    public void Sequential_replacement_writes_complete_bytes_and_cleans_temporary()
    {
        string path = _tree.WriteText("cache/texture.dds", "old version");

        AtomicFile.Write(path, "new "u8, "complete version"u8);

        Assert.Equal("new complete version", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.partial"));
    }

    [Fact(Skip = "Requires POSIX rename-over-open-file semantics", SkipUnless = nameof(IsUnix))]
    public void A_live_reader_keeps_the_old_bytes_until_it_reopens()
    {
        string path = _tree.WriteText("cache/texture.dds", "old version");
        using var reader = new StreamReader(OpenReader(path));

        AtomicFile.Write(path, "new "u8, "complete version"u8);

        Assert.Equal("old version", reader.ReadToEnd());
        using var reopened = new StreamReader(OpenReader(path));
        Assert.Equal("new complete version", reopened.ReadToEnd());
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.partial"));
    }

    [Fact]
    public void Stale_partial_cleanup_leaves_complete_files_and_is_repeatable()
    {
        _tree.WriteText("cache/texture.dds.abc.partial", "unfinished");
        _tree.WriteText("cache/nested/other.dds.xyz.partial", "unfinished");
        string complete = _tree.WriteText("cache/nested/other.dds", "finished");

        Assert.Equal(2, AtomicFile.DeleteStalePartials(_tree.PathOf("cache")));
        Assert.Equal("finished", File.ReadAllText(complete));
        Assert.Equal(0, AtomicFile.DeleteStalePartials(_tree.PathOf("cache")));
        Assert.Equal(0, AtomicFile.DeleteStalePartials(_tree.PathOf("missing")));
    }

    [Fact]
    public void Failed_replacement_leaves_the_original_destination_and_removes_the_temporary_file()
    {
        string original = _tree.WriteText("cache/occupied/keep.txt", "original");
        string destination = _tree.PathOf("cache/occupied");

        Exception? error = Record.Exception(() => AtomicFile.Write(destination, "replacement"u8));

        Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
        Assert.Equal("original", File.ReadAllText(original));
        Assert.Equal([destination], Directory.GetFileSystemEntries(_tree.PathOf("cache")));
    }

    [Fact(Skip = "Requires POSIX rename-over-open-file semantics", SkipUnless = nameof(IsUnix))]
    public async Task Concurrent_readers_see_only_complete_generations()
    {
        const int length = 65_536;
        string path = _tree.PathOf("cache/texture.dds");
        AtomicFile.Write(path, new byte[length]);
        CancellationToken token = TestContext.Current.CancellationToken;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task[] readers = Enumerable.Range(0, 4).Select(async _ =>
        {
            await start.Task.WaitAsync(token);
            byte[] generation = new byte[length];
            for (int i = 0; i < 24; i++)
            {
                await using FileStream reader = OpenReader(path);
                await reader.ReadExactlyAsync(generation, token);
                Assert.Equal(length, reader.Length);
                Assert.Equal(-1, generation.AsSpan().IndexOfAnyExcept(generation[0]));
            }
        }).ToArray();

        Task writer = Task.Run(async () =>
        {
            await start.Task.WaitAsync(token);
            byte[] generation = new byte[length];
            for (byte i = 1; i <= 24; i++)
            {
                token.ThrowIfCancellationRequested();
                Array.Fill(generation, i);
                AtomicFile.Write(path, generation);
            }
        }, token);

        start.SetResult();
        await Task.WhenAll(readers.Append(writer)).WaitAsync(TimeSpan.FromSeconds(10), token);
        Assert.All(File.ReadAllBytes(path), value => Assert.Equal(24, value));
    }

    [Fact(Skip = "Requires POSIX rename-over-open-file semantics", SkipUnless = nameof(IsUnix))]
    public async Task Cancelling_an_open_reader_does_not_prevent_replacement()
    {
        string path = _tree.WriteText("cache/texture.dds", "old texture");
        CancellationToken token = TestContext.Current.CancellationToken;
        await using FileStream reader = OpenReader(path);
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token);
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadExactlyAsync(new byte[8], cancelled.Token).AsTask());

        AtomicFile.Write(path, "new texture"u8);

        byte[] original = new byte[11];
        await reader.ReadExactlyAsync(original, token);
        Assert.Equal("old texture", Encoding.UTF8.GetString(original));
        Assert.Equal("new texture", await File.ReadAllTextAsync(path, token));
    }

    [Fact]
    public void Log_rotation_keeps_logging_when_a_reader_is_open()
    {
        string log = _tree.WriteText("logs/orthostreamxp-locked.log", "active log header\n");
        string backup = _tree.WriteText("logs/orthostreamxp-locked.log.1", "previous backup\n");
        using (var seed = new FileStream(log, FileMode.Open, FileAccess.Write))
            seed.SetLength(20L * 1024 * 1024);

        using var activeReader = new StreamReader(OpenReader(log));
        using var backupReader = new StreamReader(OpenReader(backup));
        var timeout = TimeSpan.FromSeconds(5);
        try
        {
            Log.Configure(LogOutput.File, log);
            Log.Info("line triggering rotation");
            Assert.True(Log.Flush(timeout));
            Log.Info("line after rotation attempt");
            Assert.True(Log.Flush(timeout));

            Assert.Equal("active log header", activeReader.ReadLine());
            Assert.Equal("previous backup", backupReader.ReadLine());
            using var current = new StreamReader(OpenReader(log));
            current.BaseStream.Seek(-Math.Min(256, current.BaseStream.Length), SeekOrigin.End);
            Assert.Contains("line after rotation attempt", current.ReadToEnd(), StringComparison.Ordinal);
        }
        finally
        {
            Log.Configure(LogOutput.Console, null);
        }
    }

    [Fact(Skip = "Requires POSIX rename-over-open-file semantics", SkipUnless = nameof(IsUnix))]
    public void Log_rotation_preserves_live_readers_and_reopens_a_new_file()
    {
        string log = _tree.WriteText("logs/orthostreamxp-current.log", "active log header\n");
        string backup = _tree.WriteText("logs/orthostreamxp-current.log.1", "previous backup\n");
        using (var seed = new FileStream(log, FileMode.Open, FileAccess.Write))
            seed.SetLength(20L * 1024 * 1024);

        using var activeReader = new StreamReader(OpenReader(log));
        using var backupReader = new StreamReader(OpenReader(backup));
        var timeout = TimeSpan.FromSeconds(5);
        try
        {
            Log.Configure(LogOutput.File, log);
            Log.Info("last line before rotation");
            Assert.True(Log.Flush(timeout));
            Log.Info("first line after rotation");
            Assert.True(Log.Flush(timeout));

            Assert.Equal("active log header", activeReader.ReadLine());
            Assert.Equal("previous backup", backupReader.ReadLine());
            using var rotated = new StreamReader(OpenReader(backup));
            Assert.Equal("active log header", rotated.ReadLine());
            rotated.DiscardBufferedData();
            rotated.BaseStream.Seek(-128, SeekOrigin.End);
            Assert.Contains("last line before rotation", rotated.ReadToEnd(), StringComparison.Ordinal);
            using var current = new StreamReader(OpenReader(log));
            Assert.Contains("first line after rotation", current.ReadToEnd(), StringComparison.Ordinal);
        }
        finally
        {
            Log.Configure(LogOutput.Console, null);
        }
    }

    private static FileStream OpenReader(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);

    public void Dispose() => _tree.Dispose();
}

[CollectionDefinition(nameof(AtomicStorage), DisableParallelization = true)]
public sealed class AtomicStorage;
