using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Windows;

namespace UsageWidget.Services;

public static class TranslationService
{
    private static readonly string[] SupportedLanguages = ["en", "fr", "es"];
    private static Dictionary<string, string> _strings = new(StringComparer.OrdinalIgnoreCase);

    public static string CurrentLanguage { get; private set; } = "en";

    public static void SetLanguage(string? language)
    {
        var normalized = SupportedLanguages.Contains(language, StringComparer.OrdinalIgnoreCase)
            ? language!.ToLowerInvariant()
            : "en";

        var english = LoadLanguage("en");
        var selected = normalized == "en" ? english : LoadLanguage(normalized);
        _strings = new Dictionary<string, string>(english, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in selected)
        {
            _strings[entry.Key] = entry.Value;
        }

        CurrentLanguage = normalized;
        var culture = CultureInfo.GetCultureInfo(normalized switch
        {
            "fr" => "fr-FR",
            "es" => "es-ES",
            _ => "en-US"
        });
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;

        if (Application.Current is not null)
        {
            foreach (var entry in _strings)
            {
                Application.Current.Resources[entry.Key] = entry.Value;
            }
        }
    }

    public static string Get(string key) =>
        _strings.TryGetValue(key, out var value) ? value : key;

    public static string Format(string key, params object[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), arguments);

    private static Dictionary<string, string> LoadLanguage(string language)
    {
        var assembly = Assembly.GetExecutingAssembly();
        var suffix = $".Locales.{language}.json";
        var resourceName = assembly.GetManifestResourceNames()
            .FirstOrDefault(name => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Missing embedded translation: {language}");

        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Unable to load translation: {language}");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
            ?? new Dictionary<string, string>();
    }
}
