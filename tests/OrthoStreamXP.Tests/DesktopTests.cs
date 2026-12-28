using System.Diagnostics;

namespace OrthoStreamXP.Tests;

public sealed class DesktopTests : IDisposable
{
    private readonly TempTree _tree = new();

    [Fact]
    public void Tokenizer_preserves_empty_arguments_quotes_and_literal_shell_characters()
    {
        Assert.Equal(["--name=New York", "", "qu\"ote", @"C:\tiles\", "'literal'", "$HOME;ok", "Łódź"],
            LaunchArguments.Parse("""--name="New York" "" "qu\"ote" C:\tiles\ 'literal' $HOME;ok Łódź"""));
        Assert.Equal([@"x\", "tail"], LaunchArguments.Parse(""" "x\\" tail """));
        Assert.Empty(LaunchArguments.Parse(" \t "));
        Assert.Throws<SettingsException>(() => LaunchArguments.Parse("open \""));
        Assert.Throws<SettingsException>(() => LaunchArguments.Parse("bad\0value"));
    }

    [Fact(Skip = "Requires macOS", SkipUnless = nameof(IsMac))]
    public void Discovery_uses_install_records_first_and_requires_a_directory_bundle()
    {
        if (!OperatingSystem.IsMacOS()) return;
        string first = Install("Łódź 12");
        string second = Install("recorded 11");
        string applications = Install("Applications/X-Plane 12");
        string steam = Install("Library/Application Support/Steam/steamapps/common/X-Plane 12");
        _tree.WriteText("Library/Preferences/x-plane_install_12.txt", $"  {first}/\nrelative\ninvalid\0path\n{first}\n");
        _tree.WriteText("Library/Preferences/x-plane_install_11.txt", $"{second}\n{first}\n");
        _tree.WriteText("recorded 11/X-Plane.app", "regular file");
        Directory.CreateDirectory(Path.Join(first, "X-Plane.app"));
        var desktop = new MacOsDesktop(new MacOsStorage(_tree.Root), _tree.Root, _tree.PathOf("Applications"), _ => [], _ => { });

        Assert.Equal([first, second, applications, steam], desktop.FindXPlaneFolders());
        Assert.Equal(Path.Join(first, "X-Plane.app"), desktop.XPlaneProgram(first));
        Assert.Null(desktop.XPlaneProgram(second));
        Assert.Null(desktop.XPlaneProgram(steam));
    }

    [Fact(Skip = "Requires macOS", SkipUnless = nameof(IsMac))]
    public void Process_fallback_checks_bundle_executables_and_preserves_ids_and_start_times()
    {
        if (!OperatingSystem.IsMacOS()) return;
        DateTime started = DateTime.Now;
        var missing = new DesktopDiscovery.ProcessSnapshot(new(7, null), null);
        string first = _tree.PathOf("First/X-Plane.app/Contents/MacOS/X-Plane");
        string second = _tree.PathOf("Second/X-Plane.app/Contents/MacOS/SimExecutable");
        _tree.WriteText("Second/X-Plane.app/Contents/Info.plist",
            "<plist><dict><key>CFBundleExecutable</key><string>SimExecutable</string></dict></plist>");
        bool available = true;
        var desktop = new MacOsDesktop(new MacOsStorage(_tree.Root), _tree.Root, _tree.Root,
            named => available
                ? named ? [missing] : [new(new(12, started), first), new(new(13, started.AddSeconds(1)), second),
                    new(new(14, started), first + " Launcher"), new(new(15, started), _tree.PathOf("X-Plane"))]
                : null, _ => { });

        Assert.Equal([new(12, started), new Simulator(13, started.AddSeconds(1))], desktop.Running());
        available = false;
        Assert.Null(desktop.Running());
    }

    [Fact(Skip = "Requires macOS", SkipUnless = nameof(IsMac))]
    public void Launch_open_and_reveal_keep_the_selected_paths_in_separate_arguments()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var calls = new List<ProcessStartInfo>();
        var desktop = new MacOsDesktop(new MacOsStorage(_tree.Root), _tree.Root, _tree.Root, _ => [], calls.Add);
        string file = _tree.WriteText("scenery/Łódź scenery.txt", "test");
        string bundle = _tree.PathOf("selected copy/X-Plane.app");
        desktop.StartXPlane(bundle, """--name "Łódź scenery" "" $HOME;test""");
        desktop.StartXPlane(bundle, "");
        desktop.Open("https://example.com/");
        desktop.Reveal(file);
        desktop.Reveal(Path.Join(Path.GetDirectoryName(file), "missing.txt"));
        Assert.Equal(["-a", bundle, "--args", "--name", "Łódź scenery", "", "$HOME;test"], calls[0].ArgumentList);
        Assert.Equal(Path.GetDirectoryName(bundle), calls[0].WorkingDirectory);
        Assert.Equal(["-a", bundle], calls[1].ArgumentList);
        Assert.Equal(["https://example.com/"], calls[2].ArgumentList);
        Assert.Equal(["-R", file], calls[3].ArgumentList);
        Assert.Equal([Path.GetDirectoryName(file)!], calls[4].ArgumentList);
        Assert.All(calls, call =>
        {
            Assert.Equal("/usr/bin/open", call.FileName);
            Assert.False(call.UseShellExecute);
        });
        Assert.Throws<ArgumentException>(() => OpenCommand.Open("-n"));
        Assert.Throws<IOException>(() => OpenCommand.Run(new ProcessStartInfo("/usr/bin/false") { RedirectStandardError = true }));
    }

    private string Install(string path)
    {
        Directory.CreateDirectory(_tree.PathOf($"{path}/Custom Scenery"));
        return _tree.PathOf(path);
    }

    public static bool IsMac => OperatingSystem.IsMacOS();
    public void Dispose() => _tree.Dispose();
}
