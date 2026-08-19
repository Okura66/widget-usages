using System.Windows;
using System.Windows.Media;

namespace UsageWidget.Services;

public static class ThemeService
{
    public const string DefaultTheme = "graphite";
    private const string PreviewEnvironmentVariable = "USAGE_WIDGET_THEME_PREVIEW";

    private static readonly IReadOnlyDictionary<string, ThemePalette> Palettes =
        new Dictionary<string, ThemePalette>(StringComparer.OrdinalIgnoreCase)
        {
            ["graphite"] = new(
                "#FFF7F7F5", "#FFA9AAA7", "#FF747672",
                "#B5222427", "#19FFFFFF", "#FF34373A",
                "#F4161719", "#28FFFFFF", "#1438D9A9", "#16D97757",
                "#FF202225", "#32FFFFFF", "#24FFFFFF", "#FF000000"),
            ["midnight"] = new(
                "#FFF4F8FF", "#FFA5B4C8", "#FF64758D",
                "#C5142030", "#2A6685AA", "#FF26364C",
                "#F20B1220", "#385979A0", "#293A86FF", "#2427D8C0",
                "#FF111C2C", "#3A6685AA", "#305979A0", "#FF020711"),
            ["ember"] = new(
                "#FFFFF8F0", "#FFC4AEA1", "#FF816F65",
                "#C5322420", "#2EFFB477", "#FF493831",
                "#F4211713", "#38E8A36E", "#24FFB454", "#29E85C3D",
                "#FF2A1E1A", "#3AFFB477", "#30E8A36E", "#FF120805"),
            ["frost"] = new(
                "#FF17211D", "#FF53615B", "#FF7A8781",
                "#DCFFFFFF", "#26182C24", "#FFD0D8D4",
                "#F2E9EFED", "#401C3028", "#4037C8A2", "#38F0A070",
                "#FFF7FAF8", "#30182C24", "#25182C24", "#8021342C"),
            ["violet"] = new(
                "#FFFBF7FF", "#FFB9AFC8", "#FF776E86",
                "#C8282034", "#32AB8CFF", "#FF3B3048",
                "#F4191325", "#3AAB8CFF", "#325A7DFF", "#30C05BFF",
                "#FF23192F", "#3CAB8CFF", "#30AB8CFF", "#FF09030F")
        };

    public static void ApplyStartupTheme()
    {
        var previewTheme = Environment.GetEnvironmentVariable(PreviewEnvironmentVariable);
        var savedTheme = WidgetSettingsService.Load().Theme;
        Apply(string.IsNullOrWhiteSpace(previewTheme) ? savedTheme : previewTheme);
    }

    public static string Normalize(string? theme) =>
        !string.IsNullOrWhiteSpace(theme) && Palettes.ContainsKey(theme)
            ? theme.ToLowerInvariant()
            : DefaultTheme;

    public static void Apply(string? theme)
    {
        var palette = Palettes[Normalize(theme)];
        SetBrush("TextPrimaryBrush", palette.TextPrimary);
        SetBrush("TextSecondaryBrush", palette.TextSecondary);
        SetBrush("TextMutedBrush", palette.TextMuted);
        SetBrush("CardBrush", palette.Card);
        SetBrush("CardBorderBrush", palette.CardBorder);
        SetBrush("TrackBrush", palette.Track);
        SetBrush("WindowBrush", palette.Window);
        SetBrush("WindowBorderBrush", palette.WindowBorder);
        SetBrush("AmbientTopBrush", palette.AmbientTop);
        SetBrush("AmbientBottomBrush", palette.AmbientBottom);
        SetBrush("SettingsPanelBrush", palette.SettingsPanel);
        SetBrush("SettingsBorderBrush", palette.SettingsBorder);
        SetBrush("SeparatorBrush", palette.Separator);
        Application.Current.Resources["WindowShadowColor"] = ParseColor(palette.Shadow);
    }

    private static void SetBrush(string key, string color) =>
        Application.Current.Resources[key] = new SolidColorBrush(ParseColor(color));

    private static Color ParseColor(string color) =>
        (Color)ColorConverter.ConvertFromString(color);

    private sealed record ThemePalette(
        string TextPrimary,
        string TextSecondary,
        string TextMuted,
        string Card,
        string CardBorder,
        string Track,
        string Window,
        string WindowBorder,
        string AmbientTop,
        string AmbientBottom,
        string SettingsPanel,
        string SettingsBorder,
        string Separator,
        string Shadow);
}
