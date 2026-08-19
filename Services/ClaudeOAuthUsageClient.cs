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
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan RefreshTimeout = TimeSpan.FromSeconds(30);
    private static readonly HttpClient HttpClient = CreateHttpClient();

    public async Task<UsageSnapshot> GetUsageAsync(CancellationToken cancellationToken)
    {
        var credentials = ReadCredentials();
        if (credentials is null)
        {
            return Unavailable(TranslationService.Get("claudeCredentialsMissing"));
        }

        var refreshAttempted = false;
        if (credentials.ExpiresAt is { } expiresAt && expiresAt <= DateTimeOffset.UtcNow)
        {
            refreshAttempted = await TryRefreshCredentialsAsync(cancellationToken);
            credentials = ReadCredentials();
            if (credentials is null ||
                credentials.ExpiresAt is { } refreshedExpiry && refreshedExpiry <= DateTimeOffset.UtcNow)
            {
                return Unavailable(TranslationService.Get("claudeAuthenticationRequired"));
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
                    Unavailable(TranslationService.Get("claudeAuthenticationRequired")),
                    AuthRequired: true);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new FetchResult(
                    Unavailable(TranslationService.Get("claudeDirectUnavailable")),
                    AuthRequired: false);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
            return new FetchResult(ParseUsage(document.RootElement), AuthRequired: false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new FetchResult(
                Unavailable(TranslationService.Get("claudeDirectTimeout")),
                AuthRequired: false);
        }
        catch (HttpRequestException)
        {
            return new FetchResult(
                Unavailable(TranslationService.Get("claudeDirectUnavailable")),
                AuthRequired: false);
        }
        catch (JsonException)
        {
            return new FetchResult(
                Unavailable(TranslationService.Get("claudeDirectInvalidResponse")),
                AuthRequired: false);
        }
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

        foreach (var property in root.EnumerateObject())
        {
            const string prefix = "seven_day_";
            if (!property.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                property.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var model = property.Name[prefix.Length..];
            if (model is "oauth_apps" or "cowork" ||
                TryParseWindow(root, property.Name, 10_080, ModelLabel(model)) is not { } window)
            {
                continue;
            }

            modelSpecific.Add(window);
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
        new("Claude Code", null, null, null, DateTimeOffset.Now, error);

    private sealed record ClaudeCredentials(string AccessToken, DateTimeOffset? ExpiresAt);
    private sealed record FetchResult(UsageSnapshot Snapshot, bool AuthRequired);
}
