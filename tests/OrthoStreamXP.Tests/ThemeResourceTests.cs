using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using OrthoStreamXP.Gui;

namespace OrthoStreamXP.Tests;

[Collection(nameof(HeadlessDesktop))]
public sealed class ThemeResourceTests(HeadlessSession fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Fluent_brushes_are_available_in_each_theme(bool dark) => fixture.Dispatch(() =>
    {
        var variant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        string[] keys =
        [
            "SolidBackgroundFillColorBaseBrush", "SolidBackgroundFillColorSecondaryBrush", "SolidBackgroundFillColorTertiaryBrush",
            "LayerFillColorDefaultBrush", "CardBackgroundFillColorDefaultBrush", "CardBackgroundFillColorSecondaryBrush", "CardStrokeColorDefaultBrush",
            "TextFillColorPrimaryBrush", "TextFillColorSecondaryBrush", "TextFillColorTertiaryBrush", "TextFillColorDisabledBrush",
            "TextOnAccentFillColorPrimaryBrush", "AccentFillColorDefaultBrush", "AccentTextFillColorPrimaryBrush",
            "SubtleFillColorSecondaryBrush", "SubtleFillColorTertiaryBrush", "ControlStrongFillColorDefaultBrush",
            "ControlStrongFillColorDisabledBrush", "ControlStrongStrokeColorDefaultBrush", "SystemFillColorAttentionBrush",
            "SystemFillColorCautionBrush", "SystemFillColorCriticalBrush", "SystemFillColorSuccessBrush",
            "InfoBarErrorSeverityBackgroundBrush", "InfoBarInformationalSeverityBackgroundBrush", "InfoBarSuccessSeverityBackgroundBrush",
            "InfoBarWarningSeverityBackgroundBrush",
        ];
        foreach (string key in keys)
        {
            Assert.True(Application.Current!.TryFindResource(key, variant, out object? brush), key);
            Assert.IsAssignableFrom<IBrush>(brush);
        }
    });

    [Theory]
    [InlineData(null, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData("", false)]
    [InlineData(" ", true)]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void Visibility_and_inversion_preserve_the_original_truth_table(object? value, bool visible)
    {
        var converter = new VisibleWhen();
        Assert.Equal(visible, converter.Convert(value, typeof(bool), null, CultureInfo.InvariantCulture));
        Assert.Equal(!visible, converter.Convert(value, typeof(bool), "Invert", CultureInfo.InvariantCulture));
        Assert.Equal(visible, converter.Convert(value, typeof(bool), "invert", CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Unset_is_missing_and_equality_is_ordinal()
    {
        var visible = new VisibleWhen();
        var equal = new EqualsParameter();
        Assert.Equal(false, visible.Convert(AvaloniaProperty.UnsetValue, typeof(bool), null, CultureInfo.InvariantCulture));
        Assert.Equal(true, equal.Convert(AvaloniaProperty.UnsetValue, typeof(bool), null, CultureInfo.InvariantCulture));
        Assert.Equal(false, equal.Convert("light", typeof(bool), "Light", CultureInfo.InvariantCulture));
        Assert.Equal(true, equal.Convert(2, typeof(bool), "2", CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Selected_sidebar_item_keeps_content_presenter_transparent(bool dark) => fixture.Dispatch(() =>
    {
        Application.Current!.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        var page = new StubPage();
        var list = new ListBox
        {
            Classes = { "Sidebar" },
            ItemsSource = new[] { new NavItem("Home", Icons.Home, page), new NavItem("Cache", Icons.HardDrive, page) },
            SelectedIndex = 1,
        };
        var window = new Window { Width = 300, Height = 200, Content = list };
        window.Show();
        try
        {
            window.UpdateLayout();
            var item = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(1));
            ContentPresenter presenter = Assert.Single(item.GetVisualDescendants().OfType<ContentPresenter>());
            Assert.Equal(Brushes.Transparent, presenter.Background);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task Tabs_use_compact_headers_and_choice_cards_stretch_to_full_width() => fixture.Dispatch(() =>
    {
        var tab = new TabItem { Header = "Quality", Content = new RadioButton { Classes = { "ChoiceCard" }, Content = "Balanced" } };
        var tabs = new TabControl { ItemsSource = new[] { tab } };
        var window = new Window { Width = 600, Height = 300, Content = tabs };
        window.Show();
        try
        {
            window.UpdateLayout();
            Assert.Equal(14, tab.FontSize);
            var card = Assert.IsType<RadioButton>(tab.Content);
            Assert.Equal(HorizontalAlignment.Stretch, card.HorizontalAlignment);
            Assert.True(card.Bounds.Width > 500, $"Expected stretched choice card width, got {card.Bounds.Width}");
        }
        finally
        {
            window.Close();
        }
    });

    private sealed class StubPage : IPage
    {
        public void OnShown() { }
    }
}
