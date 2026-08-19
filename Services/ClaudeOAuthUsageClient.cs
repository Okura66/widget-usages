using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using UsageWidget.Models;

namespace UsageWidget.Services;

internal sealed class ClaudeOAuthUsageClient
{
    private const string UsageUrl = "https://api.anthropic.com/api/oauth/usage";
    private const string CacheOnlyEnvironmentVariable = "USAGE_WIDGET_CLAUDE_CACHE_ONLY";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan RefreshTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ResetlessCacheLifetime = TimeSpan.FromMinutes(15);
    private static readonly HashSet<string> TechnicalModelBuckets = new(StringComparer.OrdinalIgnoreCase)
    {
        "all", "cowork", "oauth_apps", "omelette", "overage_included"
    };
    private static readonly HttpClient HttpClient = CreateHttpClient();
    private static DateTimeOffset _retryAfter = DateTimeOffset.MinValue;

    private static string CachePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "UsageWidget",
        "claude-direct-usage.json");

    public async Task<UsageSnapshot> GetUsageAsync(CancellationToken cancellationToken)
    {
        if (string.Equals(
                Environment.GetEnvironmentVariable(CacheOnlyEnvironmentVariable),
                "1",
                StringComparison.Ordinal) ||
            DateTimeOffset.UtcNow < _retryAfter)
        {
            return CachedOrUnavailable(TranslationService.Get("claudeDirectRateLimited"));
        }

        var credentials = ReadCredentials();
        if (credentials is null)
        {
            return CachedOrUnavailable(TranslationService.Get("claudeCredentialsMissing"));
        }

        var refreshAttempted = false;
        if (credentials.ExpiresAt is { } expiresAt && expiresAt <= DateTimeOffset.UtcNow)
        {
            refreshAttempted = await TryRefreshCredentialsAsync(cancellationToken);
            credentials = ReadCredentials();
            if (credentials is null ||
                credentials.ExpiresAt is { } refreshedExpiry && refreshedExpiry <= DateTimeOffset.UtcNow)
            {
                return CachedOrUnavailable(TranslationService.Get("claudeAuthenticationRequired"));
            }
        }

        var result = await FetchUsageAsync(credentials.AccessToken, cancellationToken);
        if (result.AuthRequired && !refreshAttempted &&
            await TryRefreshCredentialsAsync(cancellationToken))
        {
            credentials = ReadCredentials();
            if (credentials is not null)
            {
                result = await FetchUsageAsync(credentials.AccessToken, cancellationToken);
            }
        }

        return result.Snapshot;
    }

    private static async Task<FetchResult> FetchUsageAsync(
        string accessToken,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, UsageUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(RequestTimeout);
            using var response = await HttpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new FetchResult(
                    CachedOrUnavailable(TranslationService.Get("claudeAuthenticationRequired")),
                    AuthRequired: true);
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                _retryAfter = GetRetryAfter(response);
                return new FetchResult(
                    CachedOrUnavailable(TranslationService.Get("claudeDirectRateLimited")),
                    AuthRequired: false);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new FetchResult(
                    CachedOrUnavailable(TranslationService.Get("claudeDirectUnavailable")),
                    AuthRequired: false);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
            var snapshot = ParseUsage(document.RootElement);
            if (snapshot.IsAvailable)
            {
                SaveCachedUsage(snapshot);
            }

            return new FetchResult(snapshot, AuthRequired: false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new FetchResult(
                CachedOrUnavailable(TranslationService.Get("claudeDirectTimeout")),
                AuthRequired: false);
        }
        catch (HttpRequestException)
        {
            return new FetchResult(
                CachedOrUnavailable(TranslationService.Get("claudeDirectUnavailable")),
                AuthRequired: false);
        }
        catch (JsonException)
        {
            return new FetchResult(
                CachedOrUnavailable(TranslationService.Get("claudeDirectInvalidResponse")),
                AuthRequired: false);
        }
    }

    private static DateTimeOffset GetRetryAfter(HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter?.Date is { } date)
        {
            return date;
        }

        return DateTimeOffset.UtcNow + (retryAfter?.Delta ?? TimeSpan.FromMinutes(2));
    }

    private static void SaveCachedUsage(UsageSnapshot snapshot)
    {
        var directory = Path.GetDirectoryName(CachePath)!;
        var temporaryPath = $"{CachePath}.{Environment.ProcessId}.tmp";
        try
        {
            Directory.CreateDirectory(directory);
            var cache = new DirectUsageCache(
                snapshot.UpdatedAt,
                snapshot.Primary,
                snapshot.Secondary,
                snapshot.ModelSpecific.ToArray());
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(cache));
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

    private static UsageSnapshot CachedOrUnavailable(string error)
    {
        try
        {
            if (!File.Exists(CachePath))
            {
                return Unavailable(error);
            }

            var cache = JsonSerializer.Deserialize<DirectUsageCache>(File.ReadAllText(CachePath));
            if (cache is null)
            {
                return Unavailable(error);
            }

            var primary = KeepCachedWindow(cache.Primary, cache.UpdatedAt);
            var secondary = KeepCachedWindow(cache.Secondary, cache.UpdatedAt);
            var models = (cache.ModelSpecific ?? [])
                .Select(window => KeepCachedWindow(window, cache.UpdatedAt))
                .OfType<UsageWindow>()
                .ToArray();
            if (primary is null && secondary is null && models.Length == 0)
            {
                return Unavailable(error);
            }

            return new UsageSnapshot("Claude Code", null, primary, secondary, cache.UpdatedAt, error)
            {
                ModelSpecific = models,
                IsStale = true
            };
        }
        catch (IOException)
        {
            return Unavailable(error);
        }
        catch (UnauthorizedAccessException)
        {
            return Unavailable(error);
        }
        catch (JsonException)
        {
            return Unavailable(error);
        }
    }

    private static UsageWindow? KeepCachedWindow(UsageWindow? window, DateTimeOffset updatedAt)
    {
        if (window is null)
        {
            return null;
        }

        return window.ResetsAt is { } reset
            ? reset > DateTimeOffset.Now ? window : null
            : updatedAt > DateTimeOffset.Now - ResetlessCacheLifetime ? window : null;
    }

    private static UsageSnapshot ParseUsage(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return Unavailable(TranslationService.Get("claudeDirectInvalidResponse"));
        }

        var fiveHour = TryParseWindow(root, "five_hour", 300);
        var sevenDay = TryParseWindow(root, "seven_day", 10_080);
        var modelSpecific = new List<UsageWindow>();
        var seenModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var property in root.EnumerateObject())
        {
            const string prefix = "seven_day_";
            if (!property.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                property.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var model = property.Name[prefix.Length..];
            var window = TryParseWindow(root, property.Name, 10_080, ModelLabel(model));
            if (IsTechnicalModelBucket(model) || window is null || !seenModels.Add(model))
            {
                continue;
            }

            modelSpecific.Add(window);
        }

        if (root.TryGetProperty("limits", out var limits) && limits.ValueKind == JsonValueKind.Array)
        {
            foreach (var limit in limits.EnumerateArray())
            {
                if (limit.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var kind = GetString(limit, "kind");
                var group = GetString(limit, "group");
                if (fiveHour is null && string.Equals(kind, "session", StringComparison.OrdinalIgnoreCase))
                {
                    fiveHour = TryParseLimitWindow(limit, 300);
                    continue;
                }

                if (sevenDay is null && string.Equals(kind, "weekly_all", StringComparison.OrdinalIgnoreCase))
                {
                    sevenDay = TryParseLimitWindow(limit, 10_080);
                    continue;
                }

                if (!string.Equals(group, "weekly", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(kind, "weekly_all", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var model = GetString(limit, "scope");
                if (string.IsNullOrWhiteSpace(model) &&
                    !string.IsNullOrWhiteSpace(kind) &&
                    kind.StartsWith("weekly_", StringComparison.OrdinalIgnoreCase))
                {
                    model = kind["weekly_".Length..];
                }

                var window = string.IsNullOrWhiteSpace(model)
                    ? null
                    : TryParseLimitWindow(limit, 10_080, ModelLabel(model));
                if (string.IsNullOrWhiteSpace(model) ||
                    model.Equals("model", StringComparison.OrdinalIgnoreCase) ||
                    IsTechnicalModelBucket(model) ||
                    window is null ||
                    !seenModels.Add(model))
                {
                    continue;
                }

                modelSpecific.Add(window);
            }
        }

        var error = fiveHour is null && sevenDay is null && modelSpecific.Count == 0
            ? TranslationService.Get("claudeLimitsUnavailable")
            : null;
        return new UsageSnapshot("Claude Code", null, fiveHour, sevenDay, DateTimeOffset.Now, error)
        {
            ModelSpecific = modelSpecific
        };
    }

    private static UsageWindow? TryParseWindow(
        JsonElement root,
        string propertyName,
        long durationMinutes,
        string? label = null)
    {
        if (!root.TryGetProperty(propertyName, out var bucket) ||
            bucket.ValueKind != JsonValueKind.Object ||
            !bucket.TryGetProperty("utilization", out var utilizationElement) ||
            utilizationElement.ValueKind != JsonValueKind.Number ||
            !utilizationElement.TryGetDouble(out var utilization))
        {
            return null;
        }

        DateTimeOffset? resetsAt = bucket.TryGetProperty("resets_at", out var resetElement) &&
                                  resetElement.ValueKind == JsonValueKind.String &&
                                  resetElement.TryGetDateTimeOffset(out var parsedReset)
            ? parsedReset
            : null;
        var percent = (int)Math.Round(Math.Clamp(utilization, 0, 100));
        return new UsageWindow(percent, durationMinutes, resetsAt, label, percent >= 100);
    }

    private static UsageWindow? TryParseLimitWindow(
        JsonElement limit,
        long durationMinutes,
        string? label = null)
    {
        if (!limit.TryGetProperty("percent", out var percentElement) ||
            percentElement.ValueKind != JsonValueKind.Number ||
            !percentElement.TryGetDouble(out var rawPercent))
        {
            return null;
        }

        DateTimeOffset? resetsAt = limit.TryGetProperty("resets_at", out var resetElement) &&
                                  resetElement.ValueKind == JsonValueKind.String &&
                                  resetElement.TryGetDateTimeOffset(out var parsedReset)
            ? parsedReset
            : null;
        var percent = (int)Math.Round(Math.Clamp(rawPercent, 0, 100));
        var severity = GetString(limit, "severity");
        var isLimitReached = percent >= 100 ||
                             severity is not null &&
                             (severity.Equals("blocked", StringComparison.OrdinalIgnoreCase) ||
                              severity.Equals("exhausted", StringComparison.OrdinalIgnoreCase));
        return new UsageWindow(percent, durationMinutes, resetsAt, label, isLimitReached);
    }

    private static string? GetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static bool IsTechnicalModelBucket(string model) => TechnicalModelBuckets.Contains(model);

    private static ClaudeCredentials? ReadCredentials()
    {
        var path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".claude",
            ".credentials.json");

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (!document.RootElement.TryGetProperty("claudeAiOauth", out var oauth) ||
                !oauth.TryGetProperty("accessToken", out var tokenElement) ||
                tokenElement.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(tokenElement.GetString()))
            {
                return null;
            }

            DateTimeOffset? expiresAt = oauth.TryGetProperty("expiresAt", out var expiryElement) &&
                                       expiryElement.ValueKind == JsonValueKind.Number &&
                                       expiryElement.TryGetInt64(out var expiry)
                ? DateTimeOffset.FromUnixTimeMilliseconds(expiry)
                : null;
            return new ClaudeCredentials(tokenElement.GetString()!, expiresAt);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<bool> TryRefreshCredentialsAsync(CancellationToken cancellationToken)
    {
        var executable = FindClaudeExecutable();
        if (executable is null)
        {
            return false;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executable.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
                    ? Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe"
                    : executable,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            if (executable.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
            {
                startInfo.ArgumentList.Add("/d");
                startInfo.ArgumentList.Add("/c");
                startInfo.ArgumentList.Add(executable);
            }

            startInfo.ArgumentList.Add("-p");
            startInfo.ArgumentList.Add(".");
            startInfo.Environment.Remove("CLAUDECODE");
            startInfo.Environment.Remove("CLAUDE_CODE_ENTRYPOINT");

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return false;
            }

            process.StandardInput.Close();
            var drainOutput = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var drainError = process.StandardError.ReadToEndAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(RefreshTimeout);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
                await Task.WhenAll(drainOutput, drainError);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync(CancellationToken.None);
                }

                cancellationToken.ThrowIfCancellationRequested();
                return false;
            }

            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static string? FindClaudeExecutable()
    {
        var candidates = new List<string>();
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        candidates.Add(Path.Combine(appData, "npm", "claude.cmd"));
        candidates.Add(Path.Combine(userProfile, ".local", "bin", "claude.exe"));

        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            candidates.Add(Path.Combine(directory, "claude.exe"));
            candidates.Add(Path.Combine(directory, "claude.cmd"));
        }

        return candidates.FirstOrDefault(File.Exists);
    }

    private static string ModelLabel(string model)
    {
        var displayName = string.Join(' ', model.Split(['_', '-'], StringSplitOptions.RemoveEmptyEntries)
            .Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
        return TranslationService.Format("weeklyModel", displayName);
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("UsageWidget/1.3");
        return client;
    }

    private static UsageSnapshot Unavailable(string error) =>
        new("Claude Code", null, null, null, DateTimeOffset.Now, error) { IsStale = true };

    private sealed record ClaudeCredentials(string AccessToken, DateTimeOffset? ExpiresAt);
    private sealed record FetchResult(UsageSnapshot Snapshot, bool AuthRequired);
    private sealed record DirectUsageCache(
        DateTimeOffset UpdatedAt,
        UsageWindow? Primary,
        UsageWindow? Secondary,
        UsageWindow[]? ModelSpecific);
}
