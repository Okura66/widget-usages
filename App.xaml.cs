using System.Configuration;
using System.Windows;

using UsageWidget.Services;

namespace UsageWidget;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        ThemeService.ApplyStartupTheme();
        base.OnStartup(e);
    }
}
