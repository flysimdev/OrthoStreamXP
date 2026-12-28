using System.Text.Json;
using Avalonia;
using Avalonia.Styling;
using OrthoStreamXP.Gui;

namespace OrthoStreamXP.Tests;

/// <summary>The window's theme choice: what each entry switches the application to, and how window.json keeps it.</summary>
[Collection(nameof(HeadlessDesktop))]
public sealed class AppThemeTests(HeadlessSession fixture)
{
    [Fact]
    public void Each_choice_maps_to_its_Avalonia_variant()
    {
        Assert.Equal(ThemeVariant.Default, AppTheme.System.ToThemeVariant());
        Assert.Equal(ThemeVariant.Light, AppTheme.Light.ToThemeVariant());
        Assert.Equal(ThemeVariant.Dark, AppTheme.Dark.ToThemeVariant());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Clicks_follow_the_system_then_pin_both_themes(bool systemUsesLight)
    {
        AppTheme same = systemUsesLight ? AppTheme.Light : AppTheme.Dark;
        AppTheme other = systemUsesLight ? AppTheme.Dark : AppTheme.Light;
        ThemeChoice choice = ThemeChoice.Of(AppTheme.System);
        var seen = new List<AppTheme>();
        for (int i = 0; i < 4; i++, choice = choice.Next(() => systemUsesLight)) seen.Add(choice.Theme);

        Assert.Equal([AppTheme.System, other, same, AppTheme.System], seen);
    }

    [Fact]
    public void Each_saved_theme_shows_as_its_own_choice()
    {
        Assert.Same(ThemeChoice.System, ThemeChoice.Of(AppTheme.System));
        Assert.Same(ThemeChoice.Light, ThemeChoice.Of(AppTheme.Light));
        Assert.Same(ThemeChoice.Dark, ThemeChoice.Of(AppTheme.Dark));
    }

    [Fact]
    public void The_theme_is_kept_by_name_and_older_files_without_it_follow_the_system()
    {
        string json = JsonSerializer.Serialize(new WindowPreferences { Theme = AppTheme.Dark });

        Assert.Contains("\"Theme\":\"Dark\"", json, StringComparison.Ordinal);
        Assert.Equal(AppTheme.Dark, JsonSerializer.Deserialize<WindowPreferences>(json)!.Theme);
        Assert.Equal(AppTheme.System, JsonSerializer.Deserialize<WindowPreferences>("{\"AutoStart\":true}")!.Theme);
        Assert.Equal(AppTheme.System, JsonSerializer.Deserialize<WindowPreferences>("{\"Theme\":\"System\"}")!.Theme);
    }
    [Fact]
    public Task Pinned_themes_are_applied_then_can_switch_back_to_the_system() => fixture.Dispatch(() =>
    {
        var app = Application.Current!;
        var previous = app.RequestedThemeVariant;
        try
        {
            AppTheme.Dark.Apply();
            Assert.Equal(ThemeVariant.Dark, app.ActualThemeVariant);
            AppTheme.Light.Apply();
            Assert.Equal(ThemeVariant.Light, app.ActualThemeVariant);
            AppTheme.System.Apply();
            Assert.Equal(ThemeVariant.Default, app.RequestedThemeVariant);
        }
        finally { app.RequestedThemeVariant = previous; }
    });
}
