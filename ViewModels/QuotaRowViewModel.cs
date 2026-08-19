using System.Windows;
using UsageWidget.Models;
using UsageWidget.Services;

namespace UsageWidget.ViewModels;

public sealed class QuotaRowViewModel : BindableBase
{
    private double _percent;
    private string _label = TranslationService.Get("usageQuota");
    private string _percentText = "—";
    private string _resetText = TranslationService.Get("waitingForData");
    private DateTimeOffset? _resetsAt;
    private bool _available;
    private bool _isLimitReached;
    private Visibility _visibility = Visibility.Visible;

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

    public string PercentText
    {
        get => _percentText;
        private set => SetProperty(ref _percentText, value);
    }

    public string ResetText
    {
        get => _resetText;
        private set => SetProperty(ref _resetText, value);
    }

    public Visibility Visibility
    {
        get => _visibility;
        private set => SetProperty(ref _visibility, value);
    }

    public void Apply(UsageWindow? window, string unavailableText, bool showWhenUnavailable = true)
    {
        Visibility = window is not null || showWhenUnavailable
            ? Visibility.Visible
            : Visibility.Collapsed;
        _available = window is not null;
        _resetsAt = window?.ResetsAt;
        _isLimitReached = window?.IsLimitReached == true;

        if (window is null)
        {
            Percent = 0;
            Label = TranslationService.Get("quotaUnavailable");
            PercentText = "—";
            ResetText = unavailableText;
            return;
        }

        Percent = window.IsLimitReached ? 100 : Math.Clamp(window.UsedPercent, 0, 100);
        PercentText = window.IsLimitReached
            ? TranslationService.Get("limitReached")
            : TranslationService.Format("percentUsed", Percent);
        Label = string.IsNullOrWhiteSpace(window.Label)
            ? FormatWindowLabel(window.WindowDurationMinutes)
            : window.Label;
        RefreshCountdown();
    }

    public void RefreshCountdown()
    {
        if (!_available)
        {
            return;
        }

        if (_resetsAt is null)
        {
            ResetText = Percent <= 0
                ? TranslationService.Get("windowAvailable")
                : TranslationService.Get("resetUnknown");
            return;
        }

        var remaining = _resetsAt.Value - DateTimeOffset.Now;
        if (remaining <= TimeSpan.Zero)
        {
            ResetText = TranslationService.Get("windowReset");
        }
        else if (remaining < TimeSpan.FromHours(1))
        {
            ResetText = TranslationService.Format(
                _isLimitReached ? "limitReachedMinutes" : "resetMinutes",
                Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes)));
        }
        else if (remaining < TimeSpan.FromDays(1))
        {
            ResetText = TranslationService.Format(
                _isLimitReached ? "limitReachedHours" : "resetHours",
                (int)remaining.TotalHours,
                remaining.Minutes);
        }
        else
        {
            ResetText = TranslationService.Format(
                _isLimitReached ? "limitReachedDate" : "resetDate",
                _resetsAt.Value.ToLocalTime().ToString("ddd d MMM · HH:mm"));
        }
    }

    private static string FormatWindowLabel(long? minutes) => minutes switch
    {
        300 => TranslationService.Get("rollingFiveHours"),
        10_080 => TranslationService.Get("weeklySevenDays"),
        > 0 and < 60 => TranslationService.Format("rollingMinutes", minutes),
        >= 60 and < 1_440 => TranslationService.Format("rollingHours", minutes / 60d),
        >= 1_440 => TranslationService.Format("rollingDays", minutes / 1_440d),
        _ => TranslationService.Get("usageQuota")
    };
}
