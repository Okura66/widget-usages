using System.Net;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace UsageWidget.Services;

public sealed record MistralWebSessionCookies(
    string AdminCookieHeader,
    string? AdminCsrfToken,
    string ConsoleCookieHeader,
    string? ConsoleCsrfToken);

public sealed class MistralWebSession
{
    public static readonly Uri SubscriptionUri = new("https://admin.mistral.ai/subscription");

    private static readonly string UserDataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "UsageWidget",
        "MistralWebView2");

    private readonly SemaphoreSlim _environmentLock = new(1, 1);
    private CoreWebView2Environment? _environment;
    private WebView2? _sessionWebView;

    public async Task InitializeAsync(WebView2 webView)
    {
        var environment = await GetEnvironmentAsync();
        await webView.EnsureCoreWebView2Async(environment);
        Configure(webView.CoreWebView2);
        _sessionWebView = webView;
    }

    public async Task InitializeLoginAsync(WebView2 webView)
    {
        var environment = await GetEnvironmentAsync();
        await webView.EnsureCoreWebView2Async(environment);
        Configure(webView.CoreWebView2);
    }

    public Task<MistralWebSessionCookies?> GetAdminCookiesAsync() =>
        GetAdminCookiesAsync(_sessionWebView);

    public async Task<MistralWebSessionCookies?> GetAdminCookiesAsync(WebView2? webView)
    {
        if (webView?.CoreWebView2 is null)
        {
            return null;
        }

        if (!webView.Dispatcher.CheckAccess())
        {
            return await webView.Dispatcher
                .InvokeAsync(() => GetAdminCookiesAsync(webView))
                .Task
                .Unwrap();
        }

        var adminCookies = await webView.CoreWebView2.CookieManager.GetCookiesAsync(
            "https://admin.mistral.ai/");
        var consoleCookies = await webView.CoreWebView2.CookieManager.GetCookiesAsync(
            "https://console.mistral.ai/");
        var validAdminCookies = GetValidCookies(adminCookies);
        var validConsoleCookies = GetValidCookies(consoleCookies);

        if (!HasSessionCookie(validAdminCookies) && !HasSessionCookie(validConsoleCookies))
        {
            return null;
        }

        return new MistralWebSessionCookies(
            BuildCookieHeader(validAdminCookies),
            FindCsrfToken(validAdminCookies),
            BuildCookieHeader(validConsoleCookies),
            FindCsrfToken(validConsoleCookies));
    }

    private async Task<CoreWebView2Environment> GetEnvironmentAsync()
    {
        if (_environment is not null)
        {
            return _environment;
        }

        await _environmentLock.WaitAsync();
        try
        {
            _environment ??= await CoreWebView2Environment.CreateAsync(
                userDataFolder: UserDataFolder);
            return _environment;
        }
        finally
        {
            _environmentLock.Release();
        }
    }

    private static bool IsUsable(CoreWebView2Cookie cookie) =>
        !string.IsNullOrWhiteSpace(cookie.Name) &&
        !string.IsNullOrWhiteSpace(cookie.Value) &&
        (cookie.IsSession || cookie.Expires.ToUniversalTime() > DateTime.UtcNow);

    private static CoreWebView2Cookie[] GetValidCookies(IEnumerable<CoreWebView2Cookie> cookies) =>
        cookies
            .Where(IsUsable)
            .GroupBy(cookie => cookie.Name, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();

    private static bool HasSessionCookie(IEnumerable<CoreWebView2Cookie> cookies) =>
        cookies.Any(cookie =>
            cookie.Name.StartsWith("ory_session", StringComparison.OrdinalIgnoreCase));

    private static string BuildCookieHeader(IEnumerable<CoreWebView2Cookie> cookies) =>
        string.Join("; ", cookies.Select(cookie => $"{cookie.Name}={cookie.Value}"));

    private static string? FindCsrfToken(IEnumerable<CoreWebView2Cookie> cookies) =>
        cookies
            .FirstOrDefault(cookie => string.Equals(
                cookie.Name,
                "csrftoken",
                StringComparison.OrdinalIgnoreCase))
            ?.Value;

    private static void Configure(CoreWebView2 core)
    {
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = true;
        core.Settings.IsStatusBarEnabled = true;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
    }
}
