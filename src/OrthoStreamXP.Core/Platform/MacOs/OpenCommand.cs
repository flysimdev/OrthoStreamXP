using System.Diagnostics;

namespace OrthoStreamXP;

internal static class OpenCommand
{
    public static ProcessStartInfo Launch(string bundle, string? arguments)
    {
        bundle = Path.GetFullPath(bundle);
        ProcessStartInfo command = Create("-a", bundle);
        command.WorkingDirectory = Path.GetDirectoryName(bundle)!;
        var tokens = LaunchArguments.Parse(arguments);
        if (tokens.Count > 0) command.ArgumentList.Add("--args");
        foreach (string token in tokens) command.ArgumentList.Add(token);
        return command;
    }

    public static ProcessStartInfo Open(string target)
    {
        if (Path.IsPathFullyQualified(target)) return Create(Path.GetFullPath(target));
        if (Uri.TryCreate(target, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https" or "mailto" or "file")
            return Create(target);
        throw new ArgumentException("A full path or supported URL is required.", nameof(target));
    }

    public static ProcessStartInfo? Reveal(string file)
    {
        file = Path.GetFullPath(file);
        if (File.Exists(file) || Directory.Exists(file)) return Create("-R", file);
        return Path.GetDirectoryName(file) is { } folder && Directory.Exists(folder) ? Open(folder) : null;
    }

    private static ProcessStartInfo Create(params string[] arguments)
    {
        var command = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false, RedirectStandardError = true };
        foreach (string argument in arguments) command.ArgumentList.Add(argument);
        return command;
    }

    public static void Run(ProcessStartInfo command)
    {
        using Process process = Process.Start(command) ?? throw new IOException("Could not start the macOS open command.");
        // Drain the pipe before waiting so a full stderr pipe cannot block the child.
        string stderr = process.StandardError.ReadToEnd().Trim();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new IOException(stderr.Length > 0 ? stderr : $"macOS open exited with status {process.ExitCode}.");
    }
}
