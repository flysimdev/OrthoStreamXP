using Avalonia;
using Avalonia.Platform;
using Avalonia.Styling;

namespace OrthoStreamXP.Gui;

/// <summary>Follow the system colours or pin a light or dark theme.</summary>
internal enum AppTheme
{
    System,
    Light,
    Dark,
}

internal sealed record ThemeChoice(string Label, string Glyph, AppTheme Theme)
{
    public static ThemeChoice System { get; } = new("System theme", Icons.System, AppTheme.System);
    public static ThemeChoice Light { get; } = new("Light theme", Icons.Brightness, AppTheme.Light);
    public static ThemeChoice Dark { get; } = new("Dark theme", Icons.QuietHours, AppTheme.Dark);

    public static ThemeChoice Of(AppTheme theme) => theme switch
    {
        AppTheme.Light => Light,
        AppTheme.Dark => Dark,
        _ => System,
    };

    /// <summary>The first click changes the colours, even when following the system preference.</summary>
    public ThemeChoice Next(Func<bool> systemUsesLight)
    {
        ThemeChoice same = systemUsesLight() ? Light : Dark;
        ThemeChoice other = same == Light ? Dark : Light;
        if (this == System) return other;
        return this == other ? same : System;
    }
}

internal static class AppThemeExtensions
{
    public static ThemeVariant ToThemeVariant(this AppTheme theme) => theme switch
    {
        AppTheme.Light => ThemeVariant.Light,
        AppTheme.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };

    public static void Apply(this AppTheme theme)
    {
        if (Application.Current is { } app) app.RequestedThemeVariant = theme.ToThemeVariant();
    }

    public static bool SystemUsesLight() =>
        Application.Current?.PlatformSettings?.GetColorValues().ThemeVariant != PlatformThemeVariant.Dark;
}
