using System.Globalization;
using OrthoStreamXP.Gui;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var installer = Velopack.VelopackApp.Build().SetAutoApplyOnStartup(false);
        if (OperatingSystem.IsWindows()) installer.OnBeforeUninstallFastCallback(_ => Installation.BeforeUninstall());
        installer.Run();

        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

        IInstance? instance = null;
        Exception? startupError = null;
        try
        {
            try
            {
                instance = Platform.Current.Instances.AcquireOrSignalAsync(AppPaths.Root, CancellationToken.None)
                    .AsTask().GetAwaiter().GetResult();
                if (!instance.IsPrimary) return 0;

                LegacyNames.MoveSettings(AppContext.BaseDirectory, AppPaths.Settings);
                SettingsDocument settings = SettingsDocument.Load(AppPaths.Settings);
                LegacyNames.MoveCache(settings.Get("cache"), AppPaths.Logs, AppPaths.History);
                Directory.CreateDirectory(AppPaths.History);
                LegacyPackageNames.Move(settings.Get("base-packages"), settings.Get("cache"), settings.Get("xplane"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
                                      or WaitHandleCannotBeOpenedException)
            {
                startupError = ex;
                Log.Error("OrthoStreamXP could not start", ex);
            }

            return GuiHost.Run(args, instance, startupError);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            Log.Error("The desktop session could not start or closed unexpectedly", ex);
            return 1;
        }
        finally
        {
            if (instance is not null)
            {
                try
                {
                    if (instance.IsPrimary) Log.Close();
                }
                finally
                {
                    instance.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
            }
        }
    }
}
