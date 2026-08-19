using System.Diagnostics;
using System.Text.Json;
using UsageWidget.Models;

namespace UsageWidget.Services;

public sealed class CodexUsageService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan ResetlessCacheLifetime = TimeSpan.FromMinutes(15);

    private static string CachePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "UsageWidget",
        "codex-usage.json");

    public async Task<UsageSnapshot> GetUsageAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = await GetLiveUsageAsync(cancellationToken);
        if (snapshot.IsAvailable)
        {
            SaveCachedUsage(snapshot);
            return snapshot;
        }

        return CachedOrUnavailable(snapshot);
    }

    private static async Task<UsageSnapshot> GetLiveUsageAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));

        Process? process = null;
        try
        {
            process = Process.Start(CreateStartInfo());
            if (process is null)
            {
                return Unavailable(TranslationService.Get("codexStartFailed"));
            }
            var stderrTask = process.StandardError.ReadToEndAsync(timeout.Token);

            await SendAsync(process, new
            {
                id = 1,
                method = "initialize",
                @params = new
                {
                    clientInfo = new
                    {
                        name = "usage_widget",
                        title = "Usage Widget",
                        version = "1.0.0"
                    }
                }
            }, timeout.Token);

            using var initializeResponse = await ReadResponseAsync(process, 1, timeout.Token);
            ThrowIfRpcError(initializeResponse.RootElement);
            await SendAsync(process, new { method = "initialized", @params = new { } }, timeout.Token);
            await SendAsync(process, new { id = 2, method = "account/rateLimits/read" }, timeout.Token);

            using var usageResponse = await ReadResponseAsync(process, 2, timeout.Token);
            ThrowIfRpcError(usageResponse.RootElement);
            return ParseSnapshot(usageResponse.RootElement);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Unavailable(TranslationService.Get("codexNoResponse"));
        }
        catch (Exception ex)
        {
            return Unavailable(CleanMessage(ex.Message));
        }
        finally
        {
            if (process is { HasExited: false })
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // The short-lived local helper may already be shutting down.
                }
            }

            process?.Dispose();
        }
    }

    private static ProcessStartInfo CreateStartInfo()
    {
        var npmRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "npm");
        var npmScript = Path.Combine(npmRoot, "node_modules", "@openai", "codex", "bin", "codex.js");

        ProcessStartInfo startInfo;
        if (OperatingSystem.IsWindows() && File.Exists(npmScript))
        {
            startInfo = new ProcessStartInfo { FileName = "node.exe" };
            startInfo.ArgumentList.Add(npmScript);
            startInfo.ArgumentList.Add("app-server");
            startInfo.ArgumentList.Add("--stdio");
        }
        else
        {
            startInfo = new ProcessStartInfo { FileName = "codex" };
            startInfo.ArgumentList.Add("app-server");
            startInfo.ArgumentList.Add("--stdio");
        }

        startInfo.UseShellExecute = false;
        startInfo.RedirectStandardInput = true;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.CreateNoWindow = true;
        startInfo.StandardInputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        startInfo.StandardOutputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        return startInfo;
    }

    private static async Task SendAsync(Process process, object message, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(message, JsonOptions);
        await process.StandardInput.WriteLineAsync(json.AsMemory(), cancellationToken);
        await process.StandardInput.FlushAsync(cancellationToken);
    }

    private static async Task<JsonDocument> ReadResponseAsync(
        Process process,
        int expectedId,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            var line = await process.StandardOutput.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                throw new InvalidOperationException(TranslationService.Get("codexConnectionClosed"));
            }
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(line);
            }
            catch (JsonException)
            {
                continue;
            }

            if (document.RootElement.TryGetProperty("id", out var idElement) &&
                idElement.ValueKind == JsonValueKind.Number &&
                idElement.TryGetInt32(out var id) &&
                id == expectedId)
            {
                return document;
            }

            document.Dispose();
        }
    }

    private static void ThrowIfRpcError(JsonElement response)
    {
        if (!response.TryGetProperty("error", out var error))
        {
            return;
        }

        var message = error.TryGetProperty("message", out var messageElement)
            ? messageElement.GetString()
            : TranslationService.Get("codexError");
        throw new InvalidOperationException(message);
    }

    private static UsageSnapshot ParseSnapshot(JsonElement response)
    {
        if (!response.TryGetProperty("result", out var result))
        {
            return Unavailable(TranslationService.Get("codexIncompleteResponse"));
        }

        JsonElement limits = default;
        var hasLimits = result.TryGetProperty("rateLimits", out limits) && limits.ValueKind == JsonValueKind.Object;

        if (result.TryGetProperty("rateLimitsByLimitId", out var buckets) &&
            buckets.ValueKind == JsonValueKind.Object &&
            buckets.TryGetProperty("codex", out var codexBucket) &&
            codexBucket.ValueKind == JsonValueKind.Object)
        {
            limits = codexBucket;
            hasLimits = true;
        }

        if (!hasLimits)
        {
            return Unavailable(TranslationService.Get("codexNoQuota"));
        }

        var primary = TryParseWindow(limits, "primary");
        var secondary = TryParseWindow(limits, "secondary");
        var plan = limits.TryGetProperty("planType", out var planElement) && planElement.ValueKind == JsonValueKind.String
            ? planElement.GetString()
            : null;

        return primary is null && secondary is null
            ? Unavailable(TranslationService.Get("codexNoQuota"))
            : new UsageSnapshot("Codex", plan, primary, secondary, DateTimeOffset.Now);
    }

    private static UsageWindow? TryParseWindow(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var window) || window.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!window.TryGetProperty("usedPercent", out var usedElement) || !usedElement.TryGetInt32(out var used))
        {
            return null;
        }

        long? duration = window.TryGetProperty("windowDurationMins", out var durationElement) &&
                         durationElement.ValueKind == JsonValueKind.Number &&
                         durationElement.TryGetInt64(out var durationValue)
            ? durationValue
            : null;

        DateTimeOffset? resetsAt = window.TryGetProperty("resetsAt", out var resetElement) &&
                                  resetElement.ValueKind == JsonValueKind.Number &&
                                  resetElement.TryGetInt64(out var resetValue)
            ? DateTimeOffset.FromUnixTimeSeconds(resetValue)
            : null;

        var isLimitReached = used >= 100 && resetsAt > DateTimeOffset.Now;
        return new UsageWindow(used, duration, resetsAt, IsLimitReached: isLimitReached);
    }

    private static UsageSnapshot Unavailable(string error) =>
        new("Codex", null, null, null, DateTimeOffset.Now, error) { IsStale = true };

    private static void SaveCachedUsage(UsageSnapshot snapshot)
    {
        var directory = Path.GetDirectoryName(CachePath)!;
        var temporaryPath = $"{CachePath}.{Environment.ProcessId}.tmp";
        try
        {
            Directory.CreateDirectory(directory);
            var cache = new CodexUsageCache(
                snapshot.UpdatedAt,
                snapshot.Plan,
                snapshot.Primary,
                snapshot.Secondary);
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(cache, JsonOptions));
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

    private static UsageSnapshot CachedOrUnavailable(UsageSnapshot unavailable)
    {
        try
        {
            if (!File.Exists(CachePath))
            {
                return unavailable;
            }

            var cache = JsonSerializer.Deserialize<CodexUsageCache>(File.ReadAllText(CachePath), JsonOptions);
            if (cache is null)
            {
                return unavailable;
            }

            var primary = KeepCachedWindow(cache.Primary, cache.UpdatedAt);
            var secondary = KeepCachedWindow(cache.Secondary, cache.UpdatedAt);
            if (primary is null && secondary is null)
            {
                return unavailable;
            }

            return new UsageSnapshot(
                "Codex",
                cache.Plan,
                primary,
                secondary,
                cache.UpdatedAt,
                unavailable.Error)
            {
                IsStale = true
            };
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

    private static string CleanMessage(string message)
    {
        if (message.Contains("not recognized", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("cannot find", StringComparison.OrdinalIgnoreCase))
        {
            return TranslationService.Get("codexCliMissing");
        }

        return string.IsNullOrWhiteSpace(message)
            ? TranslationService.Get("codexUnavailable")
            : message.Trim();
    }

    private sealed record CodexUsageCache(
        DateTimeOffset UpdatedAt,
        string? Plan,
        UsageWindow? Primary,
        UsageWindow? Secondary);
}
