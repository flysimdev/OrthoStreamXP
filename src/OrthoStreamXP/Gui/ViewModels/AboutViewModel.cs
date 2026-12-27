using System.Reflection;
using System.Windows.Input;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Gui;

/// <summary>The About page: version, where things are, and the imagery credits.</summary>
internal sealed class AboutViewModel : ObservableObject, IPage
{
    public const string ProjectPage = Setup.AppUpdates.Repository;
    public const string DonationPage = "https://www.paypal.com/donate/?hosted_button_id=KHUJKNM8PXR7E";
    private DriverInfo _driver = MountDrivers.Current.Detect();

    public AboutViewModel()
    {
        OpenProject = new RelayCommand(() => Shell.Open(ProjectPage));
        OpenSettingsFile = new RelayCommand(() => Shell.Reveal(SettingsDocument.DefaultPath));
        GetDriver = new RelayCommand(() => Shell.Open(_driver.Help.AbsoluteUri));
    }

    public ICommand OpenProject { get; }
    public ICommand OpenSettingsFile { get; }
    public ICommand GetDriver { get; }

    public string Version { get; } =
        typeof(AboutViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "";

    public string DriverStatus => MountDrivers.StatusText(_driver, OperatingSystem.IsWindows());
    public bool DriverMissing => !_driver.Installed;
    public string DriverName => _driver.Name;
    public string GetDriverText => $"Get {DriverName}";

    public string SettingsFile { get; } = SettingsDocument.DefaultPath;

    public void OnShown()
    {
        _driver = MountDrivers.Current.Detect();
        Raise(nameof(DriverStatus));
        Raise(nameof(DriverMissing));
        Raise(nameof(DriverName));
        Raise(nameof(GetDriverText));
    }
}
