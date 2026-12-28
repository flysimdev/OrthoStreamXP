using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using NativeTrayIcon = Avalonia.Controls.TrayIcon;

namespace OrthoStreamXP.Gui;

internal interface ITraySurface : IDisposable
{
    bool Visible { get; set; }
    event EventHandler? Open;
    event EventHandler? Exit;
}

/// <summary>Owns the status item for one window and coordinates hidden and minimized presentation.</summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly Window _window;
    private readonly ITraySurface? _surface;
    private bool _disposed;
    public bool IsShown { get; private set; }

    public TrayIcon(Window window, ITraySurface? surface)
    {
        _window = window;
        _surface = surface;
        if (surface is not null)
        {
            surface.Open += OnOpen;
            surface.Exit += OnExit;
        }
        window.PropertyChanged += OnWindowChanged;
        window.Closed += OnWindowClosed;
    }

    public void HideWindow()
    {
        if (_disposed || !_window.IsVisible) return;
        try
        {
            if (_surface is null) throw new InvalidOperationException("The desktop has no status item.");
            _surface.Visible = true;
            if (!_surface.Visible) throw new InvalidOperationException("The desktop did not show the status item.");
            IsShown = true;
            _window.Hide();
        }
        catch (Exception ex)
        {
            Log.Error("Could not show the OrthoStreamXP status item", ex);
            ClearIcon();
            _window.WindowState = WindowState.Minimized;
        }
    }

    public void ShowWindow()
    {
        if (_disposed) return;
        if (!_window.IsVisible) _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        ClearIcon();
        bool raise = OperatingSystem.IsWindows() && !_window.Topmost;
        if (raise) _window.Topmost = true;
        try
        {
            _window.Activate();
        }
        finally
        {
            if (raise) _window.Topmost = false;
        }
    }

    private void ClearIcon()
    {
        IsShown = false;
        if (_surface is null) return;
        try { _surface.Visible = false; }
        catch (Exception ex) { Log.Error("Could not hide the OrthoStreamXP status item", ex); }
    }

    private void OnOpen(object? sender, EventArgs e) => ShowWindow();

    private void OnExit(object? sender, EventArgs e)
    {
        ShowWindow();
        _window.Close();
    }

    private void OnWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.IsVisibleProperty && _window.IsVisible) ClearIcon();
    }

    private void OnWindowClosed(object? sender, EventArgs e) => Dispose();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _window.PropertyChanged -= OnWindowChanged;
        _window.Closed -= OnWindowClosed;
        if (_surface is null) return;
        _surface.Open -= OnOpen;
        _surface.Exit -= OnExit;
        ClearIcon();
        _surface.Dispose();
    }
}

internal sealed class AvaloniaTraySurface : ITraySurface
{
    private readonly NativeTrayIcon _icon;
    private readonly NativeMenuItem _open = new("Open OrthoStreamXP"), _exit = new("Exit");
    private readonly IPlatformSettings? _settings;
    private readonly Window _window;
    private bool _disposed;

    private AvaloniaTraySurface(NativeTrayIcon icon, Window window)
    {
        _icon = icon;
        _window = window;
        var menu = new NativeMenu();
        menu.Items.Add(_open);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(_exit);
        _icon.Menu = menu;
        _icon.ToolTipText = "OrthoStreamXP";
        _open.Click += OnOpen;
        _exit.Click += OnExit;
        if (OperatingSystem.IsWindows()) _icon.Clicked += OnOpen;
        if (OperatingSystem.IsMacOS())
        {
            _settings = Application.Current?.PlatformSettings;
            if (_settings is not null) _settings.ColorValuesChanged += OnColorValuesChanged;
        }
    }

    public static ITraySurface? Create(Window window)
    {
        NativeTrayIcon? icon = null;
        try
        {
            icon = new NativeTrayIcon { IsVisible = false };
            if (icon.NativeMenuExporter is null) throw new InvalidOperationException("The desktop cannot export a status item menu.");
            return new AvaloniaTraySurface(icon, window);
        }
        catch (Exception ex)
        {
            icon?.Dispose();
            Log.Error("Could not create the OrthoStreamXP status item", ex);
            return null;
        }
    }

    public bool Visible
    {
        get => _icon.IsVisible;
        set
        {
            if (value && (_icon.Icon is null || OperatingSystem.IsMacOS())) SetIcon();
            _icon.IsVisible = value;
        }
    }

    public event EventHandler? Open;
    public event EventHandler? Exit;

    private void SetIcon()
    {
        string asset = "orthostreamxp.ico";
        if (OperatingSystem.IsMacOS())
        {
            bool dark = Application.Current?.PlatformSettings?.GetColorValues().ThemeVariant == PlatformThemeVariant.Dark;
            int pixels = _window.RenderScaling >= 1.5 ? 36 : 18;
            asset = $"Gui/Assets/Tray/{(dark ? "light" : "dark")}-{pixels}.png";
        }
        using Stream stream = AssetLoader.Open(new Uri($"avares://orthostreamxp/{asset}"));
        _icon.Icon = new WindowIcon(stream);
    }

    private void OnColorValuesChanged(object? sender, PlatformColorValues e) => Dispatcher.UIThread.Post(() =>
    {
        if (!_disposed && Visible) SetIcon();
    });

    private void OnOpen(object? sender, EventArgs e) => Open?.Invoke(this, e);
    private void OnExit(object? sender, EventArgs e) => Exit?.Invoke(this, e);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _icon.IsVisible = false;
        _icon.Clicked -= OnOpen;
        _open.Click -= OnOpen;
        _exit.Click -= OnExit;
        if (_settings is not null) _settings.ColorValuesChanged -= OnColorValuesChanged;
        _icon.Dispose();
    }
}
