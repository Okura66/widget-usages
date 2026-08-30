using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using UsageWidget.Services;
using UsageWidget.ViewModels;

namespace UsageWidget;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly MistralWebSession _mistralSession = new();
    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _positionSaveTimer;
    private readonly CancellationTokenSource _lifetime = new();
    private WidgetSettings _settings;
    private bool _applyingSettings;
    private bool _windowReady;
    private DateTime _nextAutomaticRefresh = DateTime.MinValue;

    public MainWindow()
    {
        _settings = WidgetSettingsService.Load();
        TranslationService.SetLanguage(_settings.Language);
        InitializeComponent();

        _viewModel = new MainViewModel(new MistralUsageService(_mistralSession));
        _viewModel.ClaudeModelLimits.CollectionChanged += (_, _) => ApplyProviderVisibility();
        DataContext = _viewModel;
        ApplySettingsToControls();

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _clockTimer.Tick += ClockTimer_Tick;

        _positionSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _positionSaveTimer.Tick += (_, _) =>
        {
            _positionSaveTimer.Stop();
            SaveSettings();
        };
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        RestoreWindowSettings();
        _windowReady = true;
        _clockTimer.Start();
        try
        {
            await _mistralSession.InitializeAsync(MistralSessionWebView);
        }
        catch
        {
            // The sign-in window will surface WebView2 initialization errors when requested.
        }

        await RefreshAsync();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        _clockTimer.Stop();
        _positionSaveTimer.Stop();
        _lifetime.Cancel();
        MistralSessionWebView.Dispose();
        SaveSettings();
    }

    private void Window_LocationChanged(object? sender, EventArgs e)
    {
        if (!_windowReady || WindowState != WindowState.Normal)
        {
            return;
        }

        _positionSaveTimer.Stop();
        _positionSaveTimer.Start();
    }

    private void WindowSurface_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        WindowSurface.Clip = new RectangleGeometry(new Rect(e.NewSize), 27, 27);
    }

    private async void ClockTimer_Tick(object? sender, EventArgs e)
    {
        _viewModel.RefreshCountdowns();
        if (DateTime.Now >= _nextAutomaticRefresh)
        {
            await RefreshAsync();
        }
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed ||
            e.OriginalSource is DependencyObject source && FindParent<Button>(source) is not null)
        {
            return;
        }

        DragMove();
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        SettingsPopup.IsOpen = !SettingsPopup.IsOpen;
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async void MistralConnectButton_Click(object sender, RoutedEventArgs e)
    {
        SettingsPopup.IsOpen = false;
        var loginWindow = new MistralLoginWindow(_mistralSession)
        {
            Owner = this
        };

        if (loginWindow.ShowDialog() != true)
        {
            return;
        }

        try
        {
            await _mistralSession.InitializeAsync(MistralSessionWebView);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                TranslationService.Format("mistralWebViewError", ex.Message),
                TranslationService.Get("mistralLoginTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        ShowMistralCheckBox.IsChecked = true;
        _settings = _settings with { ShowMistral = true };
        ApplyProviderVisibility();
        SaveSettings();
        await RefreshAsync();
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private async void LanguageComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_applyingSettings || LanguageComboBox.SelectedItem is not ComboBoxItem item || item.Tag is not string language)
        {
            return;
        }

        TranslationService.SetLanguage(language);
        _settings = _settings with { Language = language };
        SaveSettings();
        await RefreshAsync();
    }

    private void ThemeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_applyingSettings || ThemeComboBox.SelectedItem is not ComboBoxItem item || item.Tag is not string theme)
        {
            return;
        }

        theme = ThemeService.Normalize(theme);
        ThemeService.Apply(theme);
        _settings = _settings with { Theme = theme };
        SaveSettings();
    }

    private void SettingsCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_applyingSettings)
        {
            return;
        }

        if (ReferenceEquals(sender, StartWithWindowsCheckBox))
        {
            try
            {
                AutoStartService.SetEnabled(StartWithWindowsCheckBox.IsChecked == true);
            }
            catch (Exception ex)
            {
                StartWithWindowsCheckBox.IsChecked = AutoStartService.IsEnabled();
                MessageBox.Show(
                    $"{TranslationService.Get("autostartError")}\n\n{ex.Message}",
                    TranslationService.Get("autostartErrorTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }
        }

        Topmost = AlwaysOnTopCheckBox.IsChecked == true;
        _settings = _settings with
        {
            Topmost = Topmost,
            ShowCodex = ShowCodexCheckBox.IsChecked == true,
            ShowClaude = ShowClaudeCheckBox.IsChecked == true,
            ShowClaudeModels = ShowClaudeModelsCheckBox.IsChecked == true,
            ShowMistral = ShowMistralCheckBox.IsChecked == true
        };
        ApplyProviderVisibility();
        SaveSettings();
    }

    private async Task RefreshAsync()
    {
        await _viewModel.RefreshAsync(_lifetime.Token);
        _nextAutomaticRefresh = DateTime.Now.AddMinutes(5);
    }

    private void RestoreWindowSettings()
    {
        var workArea = SystemParameters.WorkArea;
        var left = _settings.Left ?? workArea.Right - Width - 24;
        var top = _settings.Top ?? workArea.Bottom - Height - 24;

        var virtualLeft = SystemParameters.VirtualScreenLeft;
        var virtualTop = SystemParameters.VirtualScreenTop;
        var virtualRight = virtualLeft + SystemParameters.VirtualScreenWidth;
        var virtualBottom = virtualTop + SystemParameters.VirtualScreenHeight;

        Left = Math.Clamp(left, virtualLeft, Math.Max(virtualLeft, virtualRight - Width));
        Top = Math.Clamp(top, virtualTop, Math.Max(virtualTop, virtualBottom - Height));
    }

    private void ApplySettingsToControls()
    {
        _applyingSettings = true;
        try
        {
            Topmost = _settings.Topmost;
            AlwaysOnTopCheckBox.IsChecked = _settings.Topmost;
            StartWithWindowsCheckBox.IsChecked = AutoStartService.IsEnabled();
            ShowCodexCheckBox.IsChecked = _settings.ShowCodex;
            ShowClaudeCheckBox.IsChecked = _settings.ShowClaude;
            ShowClaudeModelsCheckBox.IsChecked = _settings.ShowClaudeModels;
            ShowMistralCheckBox.IsChecked = _settings.ShowMistral;

            LanguageComboBox.SelectedItem = LanguageComboBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(
                    item.Tag as string,
                    TranslationService.CurrentLanguage,
                    StringComparison.OrdinalIgnoreCase));
            ThemeComboBox.SelectedItem = ThemeComboBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(
                    item.Tag as string,
                    ThemeService.Normalize(_settings.Theme),
                    StringComparison.OrdinalIgnoreCase));
            ApplyProviderVisibility();
        }
        finally
        {
            _applyingSettings = false;
        }
    }

    private void ApplyProviderVisibility()
    {
        var showCodex = ShowCodexCheckBox.IsChecked == true;
        var showClaude = ShowClaudeCheckBox.IsChecked == true;
        var showMistral = ShowMistralCheckBox.IsChecked == true;
        var showClaudeModels = showClaude && ShowClaudeModelsCheckBox.IsChecked == true;
        var modelRows = showClaudeModels
            ? Math.Min(_viewModel.ClaudeModelLimits.Count, 3)
            : 0;
        var modelHeight = modelRows * 56;

        CodexCard.Visibility = showCodex ? Visibility.Visible : Visibility.Collapsed;
        ClaudeCard.Visibility = showClaude ? Visibility.Visible : Visibility.Collapsed;
        MistralCard.Visibility = showMistral ? Visibility.Visible : Visibility.Collapsed;
        ClaudeModelLimitsScroll.Visibility = showClaudeModels ? Visibility.Visible : Visibility.Collapsed;

        if (showCodex && showClaude)
        {
            SetWidgetHeight(492 + modelHeight + (showMistral ? 165 : 0));
            CodexRow.Height = GridLength.Auto;
            ClaudeRow.Height = new GridLength(1, GridUnitType.Star);
            MistralRow.Height = showMistral ? GridLength.Auto : new GridLength(0);
        }
        else if (showCodex)
        {
            SetWidgetHeight(310 + (showMistral ? 165 : 0));
            CodexRow.Height = new GridLength(1, GridUnitType.Star);
            ClaudeRow.Height = new GridLength(0);
            MistralRow.Height = showMistral ? GridLength.Auto : new GridLength(0);
        }
        else if (showClaude)
        {
            SetWidgetHeight(390 + modelHeight + (showMistral ? 165 : 0));
            CodexRow.Height = new GridLength(0);
            ClaudeRow.Height = new GridLength(1, GridUnitType.Star);
            MistralRow.Height = showMistral ? GridLength.Auto : new GridLength(0);
        }
        else if (showMistral)
        {
            SetWidgetHeight(290);
            CodexRow.Height = new GridLength(0);
            ClaudeRow.Height = new GridLength(0);
            MistralRow.Height = new GridLength(1, GridUnitType.Star);
        }
        else
        {
            SetWidgetHeight(132);
            CodexRow.Height = new GridLength(0);
            ClaudeRow.Height = new GridLength(0);
            MistralRow.Height = new GridLength(0);
        }
    }

    private void SetWidgetHeight(double height)
    {
        if (Math.Abs(Height - height) < 0.5)
        {
            return;
        }

        var previousBottom = Top + Height;
        Height = height;
        if (!_windowReady)
        {
            return;
        }

        var workArea = SystemParameters.WorkArea;
        Top = Math.Clamp(
            previousBottom - height,
            workArea.Top,
            Math.Max(workArea.Top, workArea.Bottom - height));
    }

    private void SaveSettings()
    {
        _settings = _settings with
        {
            Left = Left,
            Top = Top,
            Topmost = Topmost,
            Language = TranslationService.CurrentLanguage,
            Theme = ThemeComboBox.SelectedItem is ComboBoxItem themeItem && themeItem.Tag is string theme
                ? ThemeService.Normalize(theme)
                : ThemeService.DefaultTheme,
            ShowCodex = ShowCodexCheckBox.IsChecked == true,
            ShowClaude = ShowClaudeCheckBox.IsChecked == true,
            ShowClaudeModels = ShowClaudeModelsCheckBox.IsChecked == true,
            ShowMistral = ShowMistralCheckBox.IsChecked == true
        };
        WidgetSettingsService.Save(_settings);
    }

    private static T? FindParent<T>(DependencyObject child) where T : DependencyObject
    {
        var current = child;
        while (current is not null)
        {
            if (current is T match)
            {
                return match;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }
}
