namespace UsageWidget.Models;

public sealed record UsageWindow(
    int UsedPercent,
    long? WindowDurationMinutes,
    DateTimeOffset? ResetsAt,
    string? Label = null,
    bool IsLimitReached = false);

public sealed record UsageSnapshot(
    string Provider,
    string? Plan,
    UsageWindow? Primary,
    UsageWindow? Secondary,
    DateTimeOffset UpdatedAt,
    string? Error = null)
{
    public IReadOnlyList<UsageWindow> ModelSpecific { get; init; } = Array.Empty<UsageWindow>();
    public bool IsStale { get; init; }

    public bool IsAvailable => Primary is not null || Secondary is not null || ModelSpecific.Count > 0;
}
