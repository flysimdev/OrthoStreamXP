using System.Globalization;
using OrthoStreamXP;
using OrthoStreamXP.Gui;
using OrthoStreamXP.Setup;

// The installer's hooks first: on install, update or uninstall Velopack runs them and ends the process here.
// A downloaded update is not installed at start (Velopack's default): only when the person chooses it on the Home page.
Velopack.VelopackApp.Build()
    .SetAutoApplyOnStartup(false)
    .OnBeforeUninstallFastCallback(_ => OrthoStreamXP.Setup.Installation.BeforeUninstall())
    .Run();

// The log, the settings file and the window's English text all use one number and date format, whatever
// the PC's regional settings (WPF needs real culture data, so invariant globalization is not an option).
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

try
{
    IInstance instance = Platform.Current.Instances.AcquireOrSignalAsync(AppPaths.Root, CancellationToken.None)
        .AsTask().GetAwaiter().GetResult();
    try
    {
        if (!instance.IsPrimary) return 0;

        // The elected owner migrates application data before the window reads it.
        LegacyNames.MoveSettings(AppContext.BaseDirectory, AppPaths.Settings);
        SettingsDocument settings = SettingsDocument.Load(AppPaths.Settings);
        LegacyNames.MoveCache(settings.Get("cache"), AppPaths.Logs, AppPaths.History);
        Directory.CreateDirectory(AppPaths.History);
        LegacyPackageNames.Move(settings.Get("base-packages"), settings.Get("cache"), settings.Get("xplane"));

        return GuiHost.Run(instance);
    }
    finally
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
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
                              or WaitHandleCannotBeOpenedException)
{
    System.Windows.MessageBox.Show(ex.Message, "OrthoStreamXP could not start", System.Windows.MessageBoxButton.OK,
        System.Windows.MessageBoxImage.Error);
    return 1;
}
