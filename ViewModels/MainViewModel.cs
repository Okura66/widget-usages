using System.Collections.ObjectModel;
using System.Windows.Media;
using UsageWidget.Models;
using UsageWidget.Services;

namespace UsageWidget.ViewModels;

public sealed class MainViewModel : BindableBase
{
    private readonly CodexUsageService _codexService = new();
    private readonly ClaudeUsageService _claudeService = new();
    private readonly MistralUsageService _mistralService;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private string _codexHeadline = "—";
    private string _claudeHeadline = "—";
    private string _mistralHeadline = "—";
    private string _codexPlanText = TranslationService.Get("accountChatGPT");
    private string _footerText = TranslationService.Get("refreshing");
    private Brush _healthBrush = new SolidColorBrush(Color.FromRgb(116, 118, 114));
    private bool _codexIsLimitReached;
    private bool _claudeIsLimitReached;
    private bool _mistralIsLimitReached;
    private bool _hasCodexData;
    private bool _hasClaudeData;
    private bool _hasMistralData;

    public QuotaRowViewModel CodexPrimary { get; } = new();
    public QuotaRowViewModel CodexSecondary { get; } = new();
    public QuotaRowViewModel ClaudePrimary { get; } = new();
    public QuotaRowViewModel ClaudeSecondary { get; } = new();
    public SpendQuotaViewModel MistralSpend { get; } = new();
    public ObservableCollection<QuotaRowViewModel> ClaudeModelLimits { get; } = [];

    public MainViewModel(MistralUsageService mistralService)
    {
        _mistralService = mistralService;
    }

    public string CodexHeadline
    {
        get => _codexHeadline;
        private set => SetProperty(ref _codexHeadline, value);
    }

    public string ClaudeHeadline
    {
        get => _claudeHeadline;
        private set => SetProperty(ref _claudeHeadline, value);
    }

    public string MistralHeadline
    {
        get => _mistralHeadline;
        private set => SetProperty(ref _mistralHeadline, value);
    }

    public string CodexPlanText
    {
        get => _codexPlanText;
        private set => SetProperty(ref _codexPlanText, value);
    }

    public string FooterText
    {
        get => _footerText;
        private set => SetProperty(ref _footerText, value);
    }

    public Brush HealthBrush
    {
        get => _healthBrush;
        private set => SetProperty(ref _healthBrush, value);
    }

    public bool CodexIsLimitReached
    {
        get => _codexIsLimitReached;
        private set => SetProperty(ref _codexIsLimitReached, value);
    }

    public bool ClaudeIsLimitReached
    {
        get => _claudeIsLimitReached;
        private set => SetProperty(ref _claudeIsLimitReached, value);
    }

    public bool MistralIsLimitReached
    {
        get => _mistralIsLimitReached;
        private set => SetProperty(ref _mistralIsLimitReached, value);
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (!await _refreshLock.WaitAsync(0, cancellationToken))
        {
            return;
        }

        try
        {
            FooterText = TranslationService.Get("refreshing");
            HealthBrush = BrushFrom("#FF747672");

            var codexTask = _codexService.GetUsageAsync(cancellationToken);
            var claudeTask = _claudeService.GetUsageAsync(cancellationToken);
            var mistralTask = _mistralService.GetUsageAsync(cancellationToken);
            await Task.WhenAll(codexTask, claudeTask, mistralTask);

            var codex = await codexTask;
            var claude = await claudeTask;
            var mistral = await mistralTask;
            if (codex.IsAvailable || !_hasCodexData)
            {
                ApplyCodex(codex);
            }

            if (claude.IsAvailable || !_hasClaudeData)
            {
                ApplyClaude(claude);
            }

            if (mistral.IsAvailable || !_hasMistralData)
            {
                ApplyMistral(mistral);
            }

            _hasCodexData |= codex.IsAvailable;
            _hasClaudeData |= claude.IsAvailable;
            _hasMistralData |= mistral.IsAvailable;

            var codexSynced = codex.IsAvailable && !codex.IsStale;
            var claudeSynced = claude.IsAvailable && !claude.IsStale;
            var mistralEnabled = _mistralService.IsConfigured;
            var mistralSynced = mistralEnabled && mistral.IsAvailable && !mistral.IsStale;
            var providerCount = mistralEnabled ? 3 : 2;
            var syncedCount = (codexSynced ? 1 : 0) +
                              (claudeSynced ? 1 : 0) +
                              (mistralSynced ? 1 : 0);
            HealthBrush = syncedCount switch
            {
                var count when count == providerCount => BrushFrom("#FF8BE5C0"),
                > 0 => BrushFrom("#FFE8B86D"),
                _ => BrushFrom("#FFE47768")
            };

            if (syncedCount == providerCount)
            {
                FooterText = TranslationService.Format("upToDate", DateTime.Now.ToString("HH:mm"));
            }
            else
            {
                var unsyncedProviders = new List<string>();
                if (!codexSynced)
                {
                    unsyncedProviders.Add(TranslationService.Get("codexTitle"));
                }

                if (!claudeSynced)
                {
                    unsyncedProviders.Add(TranslationService.Get("claudeTitle"));
                }

                if (mistralEnabled && !mistralSynced)
                {
                    unsyncedProviders.Add(TranslationService.Get("mistralTitle"));
                }

                FooterText = TranslationService.Format(
                    "unsyncedProviders",
                    string.Join(" + ", unsyncedProviders));
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public void RefreshCountdowns()
    {
        CodexPrimary.RefreshCountdown();
        CodexSecondary.RefreshCountdown();
        ClaudePrimary.RefreshCountdown();
        ClaudeSecondary.RefreshCountdown();
        MistralSpend.RefreshCountdown();
        foreach (var row in ClaudeModelLimits)
        {
            row.RefreshCountdown();
        }
    }

    private void ApplyCodex(UsageSnapshot snapshot)
    {
        var unavailable = snapshot.IsAvailable
            ? TranslationService.Get("notProvided")
            : FriendlyError(snapshot.Error, TranslationService.Get("openCodex"));
        CodexPrimary.Apply(snapshot.Primary, unavailable, showWhenUnavailable: !snapshot.IsAvailable);
        CodexSecondary.Apply(snapshot.Secondary, unavailable, showWhenUnavailable: false);
        var headlineWindow = snapshot.Primary ?? snapshot.Secondary;
        var reachedWindow = FirstReachedWindow(snapshot.Primary, snapshot.Secondary);
        CodexIsLimitReached = reachedWindow is not null;
        CodexHeadline = headlineWindow is null ? "—" : $"{headlineWindow.UsedPercent} %";
        CodexPlanText = string.IsNullOrWhiteSpace(snapshot.Plan)
            ? TranslationService.Get("accountChatGPT")
            : TranslationService.Format("accountChatGPTPlan", FormatPlan(snapshot.Plan));
    }

    private void ApplyClaude(UsageSnapshot snapshot)
    {
        var unavailable = snapshot.IsAvailable
            ? TranslationService.Get("notProvided")
            : FriendlyError(snapshot.Error, TranslationService.Get("claudeDirectUnavailable"));
        ClaudePrimary.Apply(snapshot.Primary, unavailable, showWhenUnavailable: !snapshot.IsAvailable);
        ClaudeSecondary.Apply(snapshot.Secondary, unavailable, showWhenUnavailable: false);

        ClaudeModelLimits.Clear();
        foreach (var modelWindow in snapshot.ModelSpecific)
        {
            var row = new QuotaRowViewModel();
            row.Apply(modelWindow, unavailable);
            ClaudeModelLimits.Add(row);
        }

        var headlineWindow = snapshot.Primary ?? snapshot.Secondary ?? snapshot.ModelSpecific.FirstOrDefault();
        var reachedWindow = FirstReachedWindow(snapshot.Primary, snapshot.Secondary, snapshot.ModelSpecific);
        ClaudeIsLimitReached = reachedWindow is not null;
        ClaudeHeadline = headlineWindow is null ? "—" : $"{headlineWindow.UsedPercent} %";
    }

    private void ApplyMistral(MistralUsageSnapshot snapshot)
    {
        var unavailable = FriendlyError(
            snapshot.Error,
            TranslationService.Get("mistralUnavailable"));
        MistralSpend.Apply(snapshot, unavailable);
        MistralIsLimitReached = snapshot.IsAvailable && snapshot.IsLimitReached;
        MistralHeadline = snapshot.IsAvailable
            ? SpendQuotaViewModel.FormatMoney(snapshot.Used, snapshot.Currency)
            : "—";
    }

    private static UsageWindow? FirstReachedWindow(
        UsageWindow? primary,
        UsageWindow? secondary,
        IReadOnlyList<UsageWindow>? additional = null) =>
        primary is { IsLimitReached: true }
            ? primary
            : secondary is { IsLimitReached: true }
                ? secondary
                : additional?.FirstOrDefault(window => window.IsLimitReached);

    private static string FriendlyError(string? error, string fallback)
    {
        if (string.IsNullOrWhiteSpace(error))
        {
            return fallback;
        }

        return error.Length > 72 ? error[..69] + "…" : error;
    }

    private static string FormatPlan(string plan) => plan.Replace('_', ' ') switch
    {
        "plus" => "Plus",
        "pro" => "Pro",
        "business" => "Business",
        "enterprise" => "Enterprise",
        var other => other
    };

    private static SolidColorBrush BrushFrom(string color) =>
        new((Color)ColorConverter.ConvertFromString(color));
}
