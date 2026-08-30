namespace UsageWidget.Models;

public sealed record MistralUsageSnapshot(
    decimal Used,
    decimal? MonthlyLimit,
    string Currency,
    DateTimeOffset ResetsAt,
    bool IsLimitReached,
    DateTimeOffset UpdatedAt,
    string? Error = null)
{
    public bool IsAvailable { get; init; } = true;
    public bool IsStale { get; init; }
    public double? UsedPercent { get; init; }
    public decimal? VibeMonthlyLimit { get; init; }
}
