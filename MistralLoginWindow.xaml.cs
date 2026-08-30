using System.Windows;
using Microsoft.Web.WebView2.Core;
using UsageWidget.Services;

namespace UsageWidget;

public partial class MistralLoginWindow : Window
{
    private readonly MistralWebSession _session;

    public MistralLoginWindow(MistralWebSession session)
    {
        _session = session;
        InitializeComponent();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await _session.InitializeLoginAsync(LoginWebView);
            LoginWebView.CoreWebView2.NavigationStarting += CoreWebView2_NavigationStarting;
            LoginWebView.CoreWebView2.NavigationCompleted += CoreWebView2_NavigationCompleted;
            LoginWebView.CoreWebView2.NewWindowRequested += CoreWebView2_NewWindowRequested;
            LoginWebView.CoreWebView2.Navigate(MistralWebSession.SubscriptionUri.AbsoluteUri);
        }
        catch (Exception ex)
        {
            StatusTextBlock.Text = TranslationService.Format("mistralWebViewError", ex.Message);
        }
    }

    private void CoreWebView2_NavigationStarting(
        object? sender,
        CoreWebView2NavigationStartingEventArgs e)
    {
        StatusTextBlock.Text = TranslationService.Get("mistralLoginLoading");
    }

    private async void CoreWebView2_NavigationCompleted(
        object? sender,
        CoreWebView2NavigationCompletedEventArgs e)
    {
        if (!e.IsSuccess)
        {
            StatusTextBlock.Text = TranslationService.Get("mistralLoginNavigationError");
            return;
        }

        var cookies = await _session.GetAdminCookiesAsync(LoginWebView);
        CompleteButton.IsEnabled = cookies is not null;
        StatusTextBlock.Text = cookies is null
            ? TranslationService.Get("mistralLoginPrompt")
            : TranslationService.Get("mistralLoginConnected");
    }

    private void CoreWebView2_NewWindowRequested(
        object? sender,
        CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        LoginWebView.CoreWebView2.Navigate(e.Uri);
    }

    private void OpenSubscriptionButton_Click(object sender, RoutedEventArgs e) =>
        LoginWebView.CoreWebView2?.Navigate(MistralWebSession.SubscriptionUri.AbsoluteUri);

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private async void CompleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (await _session.GetAdminCookiesAsync(LoginWebView) is null)
        {
            CompleteButton.IsEnabled = false;
            StatusTextBlock.Text = TranslationService.Get("mistralLoginPrompt");
            return;
        }

        DialogResult = true;
        Close();
    }
}
