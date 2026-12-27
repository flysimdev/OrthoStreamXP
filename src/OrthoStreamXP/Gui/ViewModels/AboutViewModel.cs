using System.Reflection;
using System.Windows.Input;
using OrthoStreamXP.Setup;

namespace OrthoStreamXP.Gui;

/// <summary>The About page: version, where things are, and the imagery credits.</summary>
internal sealed class AboutViewModel : ObservableObject, IPage
{
    public const string ProjectPage = Setup.AppUpdates.Repository;
    public const string DonationPage = "https://www.paypal.com/donate/?hosted_button_id=KHUJKNM8PXR7E";
    private DesktopDriver _driver;
    private readonly Func<DesktopDriver> _probe;

    public AboutViewModel(Func<DesktopDriver>? probe = null, string? settingsPath = null)
    {
        SettingsFile = settingsPath ?? SettingsDocument.DefaultPath;
        _probe = probe ?? (() => DesktopDriver.Probe());
        _driver = _probe();
        OpenProject = new RelayCommand(() => Shell.Open(ProjectPage));
        OpenSettingsFile = new RelayCommand(() => Shell.Reveal(SettingsFile));
        GetDriver = new RelayCommand(() => Shell.Open(_driver.DownloadUri.AbsoluteUri));
    }

    public ICommand OpenProject { get; }
    public ICommand OpenSettingsFile { get; }
    public ICommand GetDriver { get; }

    public string Version { get; } =
        typeof(AboutViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "";

    public string DriverStatus => _driver.Status;
    public bool DriverMissing => !_driver.Available;
    public string DriverName => _driver.DisplayName;
    public string GetDriverText => _driver.DownloadLabel;

    public string SettingsFile { get; }

    public void OnShown()
    {
        _driver = _probe();
        Raise(nameof(DriverStatus));
        Raise(nameof(DriverMissing));
        Raise(nameof(DriverName));
        Raise(nameof(GetDriverText));
    }
}
