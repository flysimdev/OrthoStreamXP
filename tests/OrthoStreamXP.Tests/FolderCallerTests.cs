using System.Windows.Input;
using OrthoStreamXP.Gui;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class FolderCallerTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData("settings-xplane")]
    [InlineData("settings-packages")]
    [InlineData("settings-cache")]
    [InlineData("field")]
    [InlineData("setup-xplane")]
    [InlineData("setup-packages")]
    [InlineData("setup-cache")]
    [InlineData("build-target")]
    [InlineData("setup-build-target")]
    public Task Browse_uses_the_shared_picker_and_applies_the_choice_through_the_original_setter(string caller) =>
        fixture.Dispatch(async () =>
        {
            using var tree = new TempTree();
            string folder = Directory.CreateDirectory(tree.PathOf("chosen")).FullName;
            var picker = new TestFolderPicker();
            using var main = new MainViewModel(picker, startBackgroundWork: false, profileRoot: tree.Root);
            if (caller.StartsWith("setup-", StringComparison.Ordinal)) main.RunSetup();
            var field = new SettingField("test", "Test folder", "", FieldKind.Folder, (_, _) => { }, picker, () => true);
            SetupViewModel? setup = main.Setup;
            (ICommand Browse, Func<string?> Selected) action = caller switch
            {
                "settings-xplane" => (main.Settings.BrowseXPlane, () => main.Settings.XPlaneFolder),
                "settings-packages" => (main.Settings.BrowsePackages, () => main.Settings.PackagesFolder),
                "settings-cache" => (main.Settings.BrowseCache, () => main.Settings.CacheFolder),
                "field" => (field.Browse, () => field.Value),
                "setup-xplane" => (setup!.BrowseXPlane, () => setup.XPlaneOptions.Single(option => option.IsSelected).Path),
                "setup-packages" => (setup!.BrowsePackages, () => setup.PackageOptions.Single(option => option.IsSelected).Path),
                "setup-cache" => (setup!.BrowseCache, () => setup.CacheFolder),
                "build-target" => (main.BuildScenery.BrowseTarget, () => main.BuildScenery.TargetFolder),
                "setup-build-target" => (setup!.Builder.BrowseTarget, () => setup.Builder.TargetFolder),
                _ => throw new ArgumentOutOfRangeException(nameof(caller)),
            };
            try
            {
                AsyncRelayCommand command = Assert.IsType<AsyncRelayCommand>(action.Browse);
                Task pending = command.ExecuteAsync();
                Assert.False(command.CanExecute(null));
                Assert.False(field.Browse.CanExecute(null));
                Assert.Equal(1, picker.Calls);

                picker.Result.SetResult(folder);
                await pending.ConfigureAwait(true);

                Assert.Equal(folder, action.Selected());
                Assert.False(picker.IsBusy);
            }
            finally
            {
                picker.Result.TrySetResult(null);
                await main.StopBackgroundWorkAsync().ConfigureAwait(true);
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Invalid_results_and_picker_errors_are_observed_without_applying_a_folder(bool throws) => fixture.Dispatch(async () =>
    {
        var picker = new TestFolderPicker();
        Exception? error = null;
        string? selected = null;
        var saved = UiWork.ReportError;
        UiWork.ReportError = ex => error = ex;
        try
        {
            var command = FolderPicker.Command(picker, "Folder", () => selected, path => selected = path, () => true);
            Task pending = command.ExecuteAsync();
            if (throws) picker.Result.SetException(new IOException("picker failed"));
            else picker.Result.SetResult("https://example.test/not-a-local-folder");
            await pending.ConfigureAwait(true);

            Assert.Null(selected);
            Assert.IsType<IOException>(error);
            Assert.True(command.CanExecute(null));
            Assert.False(picker.IsBusy);
        }
        finally { UiWork.ReportError = saved; }
    });
}
