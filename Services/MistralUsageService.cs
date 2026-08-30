using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using UsageWidget.Models;

namespace UsageWidget.Services;

public sealed class MistralUsageService
{
    private const decimal IncludedApiMonthlyUsage = 30m;
    private const decimal IncludedVibeMonthlyUsage = 300m;
    private const string AdminVibeUsageUrl = "https://admin.mistral.ai/api/local-trpc/billing.vibeUsage?input=%7B%22json%22%3Anull%2C%22meta%22%3A%7B%22values%22%3A%5B%22undefined%22%5D%2C%22v%22%3A1%7D%7D";
    private const string VibeUsageUrl = "https://console.mistral.ai/api-ui/trpc/billing.vibeUsage?batch=1&input=%7B%220%22%3A%7B%22json%22%3Anull%2C%22meta%22%3A%7B%22values%22%3A%5B%22undefined%22%5D%2C%22v%22%3A1%7D%7D%7D";
    private static readonly HttpClient HttpClient = CreateHttpClient();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly MistralWebSession _webSession;
    private bool _hasWebSession;

    public MistralUsageService(MistralWebSession webSession)
    {
        _webSession = webSession;
    }

    private static string CachePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "UsageWidget",
        "mistral-usage.json");

    public bool IsConfigured => _hasWebSession;

    public async Task<MistralUsageSnapshot> GetUsageAsync(CancellationToken cancellationToken = default)
    {
        var cookies = await _webSession.GetAdminCookiesAsync();
        _hasWebSession = cookies is not null;
        if (cookies is null)
        {
            return CachedOrUnavailable(Unavailable(TranslationService.Get("mistralSignInRequired")));
        }

        var live = await GetLiveUsageAsync(cookies, cancellationToken);
        if (live.IsAvailable)
        {
            SaveCachedUsage(live);
            return live;
        }

        return CachedOrUnavailable(live);
    }

    private static async Task<MistralUsageSnapshot> GetLiveUsageAsync(
        MistralWebSessionCookies cookies,
        CancellationToken cancellationToken)
    {
        try
        {
            var now = DateTimeOffset.UtcNow;
            var url = $"https://admin.mistral.ai/api/billing/v2/usage?month={now.Month}&year={now.Year}";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("Accept", "*/*");
            request.Headers.TryAddWithoutValidation("Cookie", cookies.AdminCookieHeader);
            request.Headers.Referrer = new Uri("https://admin.mistral.ai/organization/usage");
            request.Headers.TryAddWithoutValidation("Origin", "https://admin.mistral.ai");
            if (!string.IsNullOrWhiteSpace(cookies.AdminCsrfToken))
            {
                request.Headers.TryAddWithoutValidation("X-CSRFTOKEN", cookies.AdminCsrfToken);
            }

            using var response = await HttpClient.SendAsync(request, cancellationToken);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.Redirect)
            {
                return Unavailable(TranslationService.Get("mistralSessionExpired"));
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return Unavailable(TranslationService.Get("mistralRateLimited"));
            }

            if (!response.IsSuccessStatusCode)
            {
                return Unavailable(TranslationService.Format(
                    "mistralHttpError",
                    (int)response.StatusCode));
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var snapshot = ParseBillingSnapshot(document.RootElement, now);
            if (!snapshot.IsAvailable)
            {
                return snapshot;
            }

            var vibeUsage = await TryGetVibeUsageAsync(cookies, cancellationToken);
            return vibeUsage is null
                ? snapshot
                : snapshot with
                {
                    UsedPercent = vibeUsage.Value.UsedPercent,
                    VibeMonthlyLimit = IncludedVibeMonthlyUsage,
                    ResetsAt = vibeUsage.Value.ResetsAt ?? snapshot.ResetsAt
                };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Unavailable(TranslationService.Get("mistralTimeout"));
        }
        catch (HttpRequestException)
        {
            return Unavailable(TranslationService.Get("mistralUnavailable"));
        }
        catch (JsonException)
        {
            return Unavailable(TranslationService.Get("mistralInvalidResponse"));
        }
    }

    private static async Task<(double UsedPercent, DateTimeOffset? ResetsAt)?> TryGetVibeUsageAsync(
        MistralWebSessionCookies cookies,
        CancellationToken cancellationToken)
    {
        var currentAdminResult = await TryFetchVibeUsageAsync(
            AdminVibeUsageUrl,
            cookies.AdminCookieHeader,
            cookies.AdminCsrfToken,
            includeTrpcSource: true,
            cancellationToken);
        if (currentAdminResult is not null || string.IsNullOrWhiteSpace(cookies.ConsoleCookieHeader))
        {
            return currentAdminResult;
        }

        return await TryFetchVibeUsageAsync(
            VibeUsageUrl,
            cookies.ConsoleCookieHeader,
            cookies.ConsoleCsrfToken,
            includeTrpcSource: false,
            cancellationToken);
    }

    private static async Task<(double UsedPercent, DateTimeOffset? ResetsAt)?> TryFetchVibeUsageAsync(
        string url,
        string cookieHeader,
        string? csrfToken,
        bool includeTrpcSource,
        CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("Accept", "*/*");
            request.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
            if (includeTrpcSource)
            {
                request.Headers.TryAddWithoutValidation("x-trpc-source", "nextjs-react");
            }

            if (!string.IsNullOrWhiteSpace(csrfToken))
            {
                request.Headers.TryAddWithoutValidation("X-CSRFToken", csrfToken);
            }

            using var response = await HttpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = document.RootElement;
            var responseRoot = root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0
                ? root[0]
                : root;
            if (responseRoot.ValueKind != JsonValueKind.Object ||
                !responseRoot.TryGetProperty("result", out var result) ||
                !result.TryGetProperty("data", out var data) ||
                !data.TryGetProperty("json", out var json) ||
                ReadDouble(json, "usage_percentage") is not { } percent ||
                percent is < 0 or > 100)
            {
                return null;
            }

            return (percent, TryReadDate(json, "reset_at"));
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    internal static MistralUsageSnapshot ParseBillingSnapshot(
        JsonElement root,
        DateTimeOffset? updatedAt = null)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return Unavailable(TranslationService.Get("mistralInvalidResponse"));
        }

        var prices = BuildPriceIndex(root);
        decimal totalCost = 0;
        var foundUsageShape = false;

        foreach (var categoryName in new[]
                 {
                     "chat", "completion", "ocr", "connectors", "audio", "audio_characters"
                 })
        {
            if (root.TryGetProperty(categoryName, out var category))
            {
                foundUsageShape = true;
                totalCost += AggregateCategory(category, prices);
            }
        }

        if (root.TryGetProperty("libraries_api", out var libraries) &&
            libraries.ValueKind == JsonValueKind.Object)
        {
            foundUsageShape = true;
            if (libraries.TryGetProperty("pages", out var pages))
            {
                totalCost += AggregateCategory(pages, prices);
            }

            if (libraries.TryGetProperty("tokens", out var tokens))
            {
                totalCost += AggregateCategory(tokens, prices);
            }

            if (libraries.TryGetProperty("audio_seconds", out var audioSeconds))
            {
                totalCost += AggregateCategory(audioSeconds, prices);
            }
        }

        if (root.TryGetProperty("fine_tuning", out var fineTuning) &&
            fineTuning.ValueKind == JsonValueKind.Object)
        {
            foundUsageShape = true;
            if (fineTuning.TryGetProperty("training", out var training))
            {
                totalCost += AggregateModels(training, prices);
            }

            if (fineTuning.TryGetProperty("storage", out var storage))
            {
                totalCost += AggregateModels(storage, prices);
            }
        }

        if (!foundUsageShape && !root.TryGetProperty("prices", out _))
        {
            return Unavailable(TranslationService.Get("mistralInvalidResponse"));
        }

        var currency = root.TryGetProperty("currency", out var currencyElement) &&
                       currencyElement.ValueKind == JsonValueKind.String
            ? currencyElement.GetString() ?? "EUR"
            : "EUR";
        var resetAt = TryReadDate(root, "end_date") ?? StartOfNextUtcMonth(DateTimeOffset.UtcNow);

        return new MistralUsageSnapshot(
            Math.Max(totalCost, 0),
            IncludedApiMonthlyUsage,
            currency.ToUpperInvariant(),
            resetAt,
            false,
            updatedAt ?? DateTimeOffset.Now);
    }

    private static Dictionary<string, decimal> BuildPriceIndex(JsonElement root)
    {
        var prices = new Dictionary<string, decimal>(StringComparer.Ordinal);
        if (!root.TryGetProperty("prices", out var priceArray) ||
            priceArray.ValueKind != JsonValueKind.Array)
        {
            return prices;
        }

        foreach (var price in priceArray.EnumerateArray())
        {
            var metric = ReadString(price, "billing_metric");
            var group = ReadString(price, "billing_group");
            var value = ReadDecimal(price, "price");
            if (metric is not null && group is not null && value is not null)
            {
                prices[BuildPriceKey(price, metric, group)] = value.Value;
            }
        }

        return prices;
    }

    private static decimal AggregateCategory(
        JsonElement category,
        IReadOnlyDictionary<string, decimal> prices)
    {
        if (category.ValueKind != JsonValueKind.Object ||
            !category.TryGetProperty("models", out var models))
        {
            return 0;
        }

        return AggregateModels(models, prices);
    }

    private static decimal AggregateModels(
        JsonElement models,
        IReadOnlyDictionary<string, decimal> prices)
    {
        if (models.ValueKind != JsonValueKind.Object)
        {
            return 0;
        }

        decimal cost = 0;
        foreach (var model in models.EnumerateObject())
        {
            if (model.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            foreach (var usageKind in new[] { "input", "output", "cached" })
            {
                if (!model.Value.TryGetProperty(usageKind, out var entries) ||
                    entries.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var entry in entries.EnumerateArray())
                {
                    var metric = ReadString(entry, "billing_metric");
                    var group = ReadString(entry, "billing_group");
                    var units = ReadDecimal(entry, "value") ?? ReadDecimal(entry, "value_paid") ?? 0;
                    if (metric is not null && group is not null &&
                        prices.TryGetValue(BuildPriceKey(entry, metric, group), out var unitPrice))
                    {
                        cost += units * unitPrice;
                    }
                }
            }
        }

        return cost;
    }

    private static string BuildPriceKey(JsonElement element, string metric, string group) =>
        string.Join(
            "::",
            ReadString(element, "event_type") ?? string.Empty,
            metric,
            group,
            ReadString(element, "api_zone") ?? string.Empty,
            ReadString(element, "service_tier") ?? string.Empty);

    private static string? ReadString(JsonElement parent, string propertyName) =>
        parent.TryGetProperty(propertyName, out var element) &&
        element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : null;

    private static decimal? ReadDecimal(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out var element))
        {
            return null;
        }

        if (element.ValueKind == JsonValueKind.Number && element.TryGetDecimal(out var number))
        {
            return number;
        }

        return element.ValueKind == JsonValueKind.String &&
               decimal.TryParse(
                   element.GetString(),
                   NumberStyles.Float,
                   CultureInfo.InvariantCulture,
                   out number)
            ? number
            : null;
    }

    private static double? ReadDouble(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out var element))
        {
            return null;
        }

        if (element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out var number))
        {
            return double.IsFinite(number) ? number : null;
        }

        return element.ValueKind == JsonValueKind.String &&
               double.TryParse(
                   element.GetString(),
                   NumberStyles.Float,
                   CultureInfo.InvariantCulture,
                   out number) &&
               double.IsFinite(number)
            ? number
            : null;
    }

    private static DateTimeOffset? TryReadDate(JsonElement root, string propertyName) =>
        ReadString(root, propertyName) is { } value &&
        DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal,
            out var date)
            ? date
            : null;

    private static DateTimeOffset StartOfNextUtcMonth(DateTimeOffset now) =>
        new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(1);

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("UsageWidget/1.0");
        return client;
    }

    private static MistralUsageSnapshot Unavailable(string error) =>
        new(0, null, "EUR", StartOfNextUtcMonth(DateTimeOffset.UtcNow), false, DateTimeOffset.Now, error)
        {
            IsAvailable = false,
            IsStale = true
        };

    private static void SaveCachedUsage(MistralUsageSnapshot snapshot)
    {
        var directory = Path.GetDirectoryName(CachePath)!;
        var temporaryPath = $"{CachePath}.{Environment.ProcessId}.tmp";
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(snapshot, JsonOptions));
            File.Move(temporaryPath, CachePath, overwrite: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        finally
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static MistralUsageSnapshot CachedOrUnavailable(MistralUsageSnapshot unavailable)
    {
        try
        {
            if (!File.Exists(CachePath))
            {
                return unavailable;
            }

            var cached = JsonSerializer.Deserialize<MistralUsageSnapshot>(
                File.ReadAllText(CachePath),
                JsonOptions);
            if (cached is null || cached.ResetsAt <= DateTimeOffset.UtcNow)
            {
                return unavailable;
            }

            return cached with { Error = unavailable.Error, IsStale = true };
        }
        catch (IOException)
        {
            return unavailable;
        }
        catch (UnauthorizedAccessException)
        {
            return unavailable;
        }
        catch (JsonException)
        {
            return unavailable;
        }
    }
}
