using System.Globalization;
using UsageWidget.Models;
using UsageWidget.Services;

namespace UsageWidget.ViewModels;

public sealed class SpendQuotaViewModel : BindableBase
{
    private double _percent;
    private string _label = TranslationService.Get("monthlyApiSpend");
    private string _amountText = "—";
    private string _quotaLabel = TranslationService.Get("vibeQuota");
    private string _quotaText = "—";
    private string _resetText = TranslationService.Get("waitingForData");
    private DateTimeOffset? _resetsAt;
    private bool _available;

    public double Percent
    {
        get => _percent;
        private set => SetProperty(ref _percent, value);
    }

    public string Label
    {
        get => _label;
        private set => SetProperty(ref _label, value);
    }

    public string AmountText
    {
        get => _amountText;
        private set => SetProperty(ref _amountText, value);
    }

    public string QuotaLabel
    {
        get => _quotaLabel;
        private set => SetProperty(ref _quotaLabel, value);
    }

    public string QuotaText
    {
        get => _quotaText;
        private set => SetProperty(ref _quotaText, value);
    }

    public string ResetText
    {
        get => _resetText;
        private set => SetProperty(ref _resetText, value);
    }

    public void Apply(MistralUsageSnapshot snapshot, string unavailableText)
    {
        _available = snapshot.IsAvailable;
        _resetsAt = snapshot.IsAvailable ? snapshot.ResetsAt : null;

        if (!snapshot.IsAvailable)
        {
            Percent = 0;
            Label = TranslationService.Get("quotaUnavailable");
            AmountText = "—";
            QuotaLabel = TranslationService.Get("vibeQuota");
            QuotaText = "—";
            ResetText = unavailableText;
            return;
        }

        Label = TranslationService.Get("monthlyApiSpend");
        QuotaLabel = TranslationService.Get("vibeQuota");
        Percent = snapshot.UsedPercent is { } usedPercent
            ? Math.Clamp(usedPercent, 0, 100)
            : snapshot.MonthlyLimit is > 0
                ? Math.Clamp((double)(snapshot.Used / snapshot.MonthlyLimit.Value * 100), 0, 100)
                : 0;
        AmountText = snapshot.MonthlyLimit is { } limit
            ? TranslationService.Format(
                "moneyUsedOfLimit",
                FormatMoney(snapshot.Used, snapshot.Currency),
                FormatMoney(limit, snapshot.Currency))
            : TranslationService.Format("moneyUsedNoLimit", FormatMoney(snapshot.Used, snapshot.Currency));
        QuotaText = snapshot.UsedPercent is { } percent && snapshot.VibeMonthlyLimit is { } vibeLimit
            ? TranslationService.Format(
                "moneyUsedOfLimit",
                FormatMoney(vibeLimit * (decimal)percent / 100, snapshot.Currency),
                FormatMoney(vibeLimit, snapshot.Currency))
            : snapshot.UsedPercent is { } percentWithoutLimit
                ? TranslationService.Format("percentUsed", percentWithoutLimit)
                : TranslationService.Get("notProvided");
        RefreshCountdown();
    }

    public void RefreshCountdown()
    {
        if (!_available || _resetsAt is null)
        {
            return;
        }

        var localReset = _resetsAt.Value.ToLocalTime();
        ResetText = TranslationService.Format("monthlyResetDate", localReset.ToString("d MMM · HH:mm"));
    }

    public static string FormatMoney(decimal amount, string currency)
    {
        var symbol = currency.ToUpperInvariant() switch
        {
            "EUR" => "€",
            "USD" => "$",
            "GBP" => "£",
            var code => code
        };
        return string.Format(CultureInfo.CurrentCulture, "{0:0.00} {1}", amount, symbol);
    }
}
