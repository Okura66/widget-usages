using System.Text.Json;
using UsageWidget.Models;

namespace UsageWidget.Services;

public sealed class ClaudeUsageService
{
    private readonly ClaudeOAuthUsageClient _oauthClient = new();

    public static string CachePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "UsageWidget",
        "claude-usage.json");

    public async Task<UsageSnapshot> GetUsageAsync(CancellationToken cancellationToken = default)
    {
        var direct = await _oauthClient.GetUsageAsync(cancellationToken);
        var cached = await GetCachedUsageAsync(cancellationToken);
        if (!direct.IsAvailable)
        {
            return cached.IsAvailable ? cached : direct;
        }

        return direct with
        {
            Primary = PreserveReachedState(direct.Primary, cached.Primary),
            Secondary = PreserveReachedState(direct.Secondary, cached.Secondary),
            ModelSpecific = direct.ModelSpecific.Count > 0
                ? direct.ModelSpecific
                : cached.ModelSpecific
        };
    }

    private static async Task<UsageSnapshot> GetCachedUsageAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(CachePath))
        {
            return Unavailable(TranslationService.Get("configureClaudeHint"));
        }

        try
        {
            await using var stream = File.Open(CachePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = document.RootElement;

            var updatedAt = root.TryGetProperty("updatedAt", out var updatedElement) &&
                            updatedElement.ValueKind == JsonValueKind.String &&
                            updatedElement.TryGetDateTimeOffset(out var parsedDate)
                ? parsedDate
                : File.GetLastWriteTimeUtc(CachePath);

            var rateLimits = root.TryGetProperty("rateLimits", out var camelLimits)
                ? camelLimits
                : root.TryGetProperty("rate_limits", out var snakeLimits)
                    ? snakeLimits
                    : default;

            if (rateLimits.ValueKind != JsonValueKind.Object)
            {
                return Unavailable(TranslationService.Get("sendClaudeRequest"));
            }

            var fiveHour = TryParseWindow(rateLimits, "five_hour", 300);
            var sevenDay = TryParseWindow(rateLimits, "seven_day", 10_080);
            var modelSpecific = ParseModelSpecificWindows(rateLimits);
            if (fiveHour is null && sevenDay is null && modelSpecific.Count == 0)
            {
                return Unavailable(TranslationService.Get("claudeLimitsUnavailable"));
            }

            return new UsageSnapshot("Claude Code", null, fiveHour, sevenDay, updatedAt)
            {
                ModelSpecific = modelSpecific
            };
        }
        catch (JsonException)
        {
            return Unavailable(TranslationService.Get("claudeCacheUnreadable"));
        }
        catch (IOException)
        {
            return Unavailable(TranslationService.Get("claudeCacheBusy"));
        }
        catch (UnauthorizedAccessException)
        {
            return Unavailable(TranslationService.Get("claudeCacheDenied"));
        }
    }

    private static UsageWindow? PreserveReachedState(UsageWindow? direct, UsageWindow? cached)
    {
        if (direct is null || direct.IsLimitReached || cached is not { IsLimitReached: true })
        {
            return direct;
        }

        var sameWindow = direct.ResetsAt is { } directReset &&
                         cached.ResetsAt is { } cachedReset &&
                         Math.Abs((directReset - cachedReset).TotalMinutes) < 1;
        return sameWindow ? direct with { IsLimitReached = true } : direct;
    }

    private static IReadOnlyList<UsageWindow> ParseModelSpecificWindows(JsonElement limits)
    {
        var windows = new List<UsageWindow>();
        var seenModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var property in limits.EnumerateObject())
        {
            const string prefix = "seven_day_";
            if (!property.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var model = property.Name[prefix.Length..];
            if (model is "overage_included" or "oauth_apps" ||
                !seenModels.Add(model))
            {
                continue;
            }

            var window = TryParseWindow(limits, property.Name, 10_080, ModelLabel(model));
            if (window is not null)
            {
                windows.Add(window);
            }
        }

        if (limits.TryGetProperty("seven_day_by_model", out var byModel) &&
            byModel.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in byModel.EnumerateObject())
            {
                if (!seenModels.Add(property.Name))
                {
                    continue;
                }

                var window = TryParseWindow(byModel, property.Name, 10_080, ModelLabel(property.Name));
                if (window is not null)
                {
                    windows.Add(window);
                }
            }
        }

        return windows;
    }

    private static UsageWindow? TryParseWindow(
        JsonElement limits,
        string name,
        long duration,
        string? label = null)
    {
        if (!limits.TryGetProperty(name, out var window) || window.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!window.TryGetProperty("used_percentage", out var percentElement) ||
            percentElement.ValueKind != JsonValueKind.Number ||
            !percentElement.TryGetDouble(out var percent))
        {
            return null;
        }

        DateTimeOffset? resetsAt = window.TryGetProperty("resets_at", out var resetElement) &&
                                  resetElement.ValueKind == JsonValueKind.Number &&
                                  resetElement.TryGetInt64(out var reset)
            ? DateTimeOffset.FromUnixTimeSeconds(reset)
            : null;

        if (resetsAt <= DateTimeOffset.Now)
        {
            return null;
        }

        var isLimitReached = window.TryGetProperty("status", out var statusElement) &&
                             statusElement.ValueKind == JsonValueKind.String &&
                             string.Equals(statusElement.GetString(), "rejected", StringComparison.OrdinalIgnoreCase) &&
                             resetsAt > DateTimeOffset.Now;

        return new UsageWindow((int)Math.Round(percent), duration, resetsAt, label, isLimitReached);
    }

    private static string ModelLabel(string model)
    {
        var displayName = string.Join(' ', model.Split(['_', '-'], StringSplitOptions.RemoveEmptyEntries)
            .Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
        return TranslationService.Format("weeklyModel", displayName);
    }

    private static UsageSnapshot Unavailable(string error) =>
        new("Claude Code", null, null, null, DateTimeOffset.Now, error);
}
