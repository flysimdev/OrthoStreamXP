using OrthoStreamXP.Gui;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Tests;

public sealed partial class WindowSettingsTests
{
    [Fact]
    public void A_folder_in_the_way_is_explained_with_a_way_out()
    {
        string mount = _tree.PathOf("X-Plane 12/Custom Scenery/XPME_Europe");
        UserProblem problem = MountController.Explain(new SettingsException(
            $"Mount point path must not already exist; WinFsp creates it while mounted: {mount} (Custom Scenery already has a folder of that name: remove or rename it)"));

        Assert.Equal("A scenery folder is in the way", problem.Title);
        Assert.Contains("folder called XPME_Europe", problem.Message, StringComparison.Ordinal);
        Assert.Equal(ProblemAction.OpenCustomScenery, problem.Action);
        Assert.Equal(ProblemAction.RunSetup, MountController.Explain(new SettingsException("Setting required: cache")).Action);
    }

    [Fact]
    public void Packages_in_Custom_Scenery_are_explained_with_where_to_put_them()
    {
        UserProblem problem = MountController.Explain(new SettingsException(
            MountSettings.InCustomScenery + ": " + _tree.PathOf("X-Plane 12/Custom Scenery/z_autoortho/scenery")));

        Assert.Equal("Your scenery packages are in Custom Scenery", problem.Title);
        Assert.Equal(SystemCheck.InCustomSceneryExplanation, problem.Message);
        Assert.Equal(ProblemAction.OpenSettings, problem.Action);
    }
}
