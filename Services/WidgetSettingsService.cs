using System.Text.Json;

namespace UsageWidget.Services;

public sealed record WidgetSettings
{
    public double? Left { get; init; }
    public double? Top { get; init; }
    public bool Topmost { get; init; } = true;
    public string Language { get; init; } = "en";
    public string Theme { get; init; } = ThemeService.DefaultTheme;
    public bool ShowCodex { get; init; } = true;
    public bool ShowClaude { get; init; } = true;
    public bool ShowClaudeModels { get; init; } = true;
    public bool ShowMistral { get; init; }
}

public static class WidgetSettingsService
{
    private static readonly string SettingsDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "UsageWidget");

    private static readonly string SettingsPath = Path.Combine(SettingsDirectory, "settings.json");

    public static WidgetSettings Load()
    {
        try
        {
            return File.Exists(SettingsPath)
                ? JsonSerializer.Deserialize<WidgetSettings>(File.ReadAllText(SettingsPath)) ?? new WidgetSettings()
                : new WidgetSettings();
        }
        catch
        {
            return new WidgetSettings();
        }
    }

    public static void Save(WidgetSettings settings)
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsPath, json);
        }
        catch
        {
            // Window state persistence should never prevent the widget from closing.
        }
    }
}
