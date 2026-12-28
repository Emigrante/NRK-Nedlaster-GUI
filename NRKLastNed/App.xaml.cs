using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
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

            // Vinduene er enkle nok til at CPU-en tegner dem uten merkbar forskjell.
            // Grafikkdriveren alene bruker ellers omtrent halvparten av programmets minne.
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

            var settings = AppSettings.Load();
            ThemeService.ApplyTheme(settings.AppTheme);

            AppUpdateService.ShowReleaseNotesIfJustUpdated();
        }
    }
}