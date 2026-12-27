using OrthoStreamXP.Gui;

namespace OrthoStreamXP.Tests;

internal sealed class TestFolderPicker : FolderPicker
{
    internal TaskCompletionSource<string?> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal int Calls { get; private set; }

    protected override Task<string?> PickCoreAsync(string title, string? start, CancellationToken cancellationToken)
    {
        Calls++;
        return Result.Task;
    }
}

public sealed class FolderPickerTests
{
    [Theory]
    [InlineData("changed")]
    [InlineData("closed")]
    [InlineData("cancelled")]
    [InlineData("accepted")]
    public async Task Picker_serializes_dialogs_and_applies_only_a_current_result(string outcome)
    {
        using var tree = new TempTree();
        var picker = new TestFolderPicker();
        var lifetime = new CancellationTokenSource();
        using (lifetime)
        {
            string? current = null;
            bool allowed = true;
            AsyncRelayCommand Command() => FolderPicker.Command(picker, "Folder", () => current, path => current = path,
                () => allowed, lifetime: lifetime.Token);
            var first = Command();
            var other = Command();
            Task pending = first.ExecuteAsync();
            Assert.False(first.CanExecute(null));
            Assert.False(other.CanExecute(null));
            await other.ExecuteAsync();
            Assert.Equal(1, picker.Calls);

            if (outcome == "changed") current = "edited meanwhile";
            if (outcome == "closed") allowed = false;
            if (outcome == "cancelled") lifetime.Cancel();
            string chosen = tree.PathOf("");
            picker.Result.SetResult(chosen);
            await pending;

            Assert.False(picker.IsBusy);
            Assert.Equal(outcome switch { "accepted" => Path.GetFullPath(chosen), "changed" => "edited meanwhile", _ => null }, current);
        }
    }
}
