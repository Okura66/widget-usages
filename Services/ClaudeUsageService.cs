using UsageWidget.Models;

namespace UsageWidget.Services;

public sealed class ClaudeUsageService
{
    private readonly ClaudeOAuthUsageClient _oauthClient = new();

    public Task<UsageSnapshot> GetUsageAsync(CancellationToken cancellationToken = default) =>
        _oauthClient.GetUsageAsync(cancellationToken);
}
