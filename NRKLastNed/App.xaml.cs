using System.Windows;
using NRKLastNed.Core.Models;
using NRKLastNed.Core.Services;
using NRKLastNed.Services;

namespace NRKLastNed
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            var settings = AppSettings.Load();
            ThemeService.ApplyTheme(settings.AppTheme);

            AppUpdateService.ShowReleaseNotesIfJustUpdated();
        }
    }
}