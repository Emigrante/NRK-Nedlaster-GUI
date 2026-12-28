using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using NRKLastNed.Core.Models;
using NRKLastNed.Core.Services;
using NRKLastNed.Mac.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NRKLastNed.Mac.Views
{
    public partial class SettingsWindow : Window
    {
        private AppSettings _settings;
        private UpdateService _toolUpdateService;
        private AppUpdateService _appUpdateService;
        private FfmpegUpdateService _ffmpegUpdateService;

        private AppUpdateInfo? _pendingAppUpdate;
        private ToolUpdateInfo? _pendingYtDlpUpdate;
        private FfmpegUpdateInfo? _pendingFfmpegUpdate;

        public SettingsWindow()
        {
            AvaloniaXamlLoader.Load(this);

            // Find named controls
            lblTvOutput = this.FindControl<TextBlock>("lblTvOutput")!;
            gridTvOutput = this.FindControl<Grid>("gridTvOutput")!;
            txtTvOutput = this.FindControl<TextBox>("txtTvOutput")!;
            txtRadioOutput = this.FindControl<TextBox>("txtRadioOutput")!;
            chkUseSameFolder = this.FindControl<CheckBox>("chkUseSameFolder")!;
            lblRadioOutput = this.FindControl<TextBlock>("lblRadioOutput")!;
            gridRadioOutput = this.FindControl<Grid>("gridRadioOutput")!;
            txtTemp = this.FindControl<TextBox>("txtTemp")!;
            chkUseSystemTemp = this.FindControl<CheckBox>("chkUseSystemTemp")!;
            pnlCustomTemp = this.FindControl<Grid>("pnlCustomTemp")!;
            cmbResolution = this.FindControl<ComboBox>("cmbResolution")!;
            cmbDefaultCodec = this.FindControl<ComboBox>("cmbDefaultCodec")!;
            cmbTheme = this.FindControl<ComboBox>("cmbTheme")!;
            cmbLogLevel = this.FindControl<ComboBox>("cmbLogLevel")!;
            cmbDownloadLogLevel = this.FindControl<ComboBox>("cmbDownloadLogLevel")!;
            chkEnableLog = this.FindControl<CheckBox>("chkEnableLog")!;
            lblAppVersion = this.FindControl<TextBlock>("lblAppVersion")!;
            btnAppUpdate = this.FindControl<Button>("btnAppUpdate")!;
            lblYtDlpVersion = this.FindControl<TextBlock>("lblYtDlpVersion")!;
            btnYtDlpUpdate = this.FindControl<Button>("btnYtDlpUpdate")!;
            lblFfmpegVersion = this.FindControl<TextBlock>("lblFfmpegVersion")!;
            btnFfmpegUpdate = this.FindControl<Button>("btnFfmpegUpdate")!;

            _settings = AppSettings.Load();
            _toolUpdateService = new UpdateService();
            _appUpdateService = new AppUpdateService();
            _ffmpegUpdateService = new FfmpegUpdateService();

            InitializeUI();
            _ = CheckVersionsAsync();
        }

        private void InitializeUI()
        {
            cmbResolution.ItemsSource = new List<string> { "2160", "1440", "1080", "720", "540", "480", "best" };
            cmbDefaultCodec.ItemsSource = VideoCodecs.All;
            cmbTheme.ItemsSource = new List<string> { "System", "Light", "Dark" };
            cmbLogLevel.ItemsSource = Enum.GetValues(typeof(LogLevel));
            cmbDownloadLogLevel.ItemsSource = new List<string> { "Info", "Debug" };

            // NY: Initialiser TV/Radio-mapper
            txtTvOutput.Text = _settings.TvOutputFolder;
            txtRadioOutput.Text = _settings.RadioOutputFolder;
            chkUseSameFolder.IsChecked = _settings.UseSameFolderForBoth;

            // Oppdater synlighet av Radio-mappe basert på delt-mappe checkbox
            UpdateFolderControls(chkUseSameFolder.IsChecked == true);

            txtTemp.Text = _settings.TempFolder;
            chkUseSystemTemp.IsChecked = _settings.UseSystemTemp;
            pnlCustomTemp.IsEnabled = !_settings.UseSystemTemp;

            cmbResolution.SelectedItem = _settings.DefaultResolution;
            cmbDefaultCodec.SelectedItem = _settings.DefaultCodec;
            cmbTheme.SelectedItem = _settings.AppTheme;

            chkEnableLog.IsChecked = _settings.EnableLogging;
            cmbLogLevel.SelectedItem = _settings.LogLevel;
            cmbDownloadLogLevel.SelectedItem = _settings.DownloadLogLevel;
        }

        private void UpdateFolderControls(bool isShared)
        {
            lblTvOutput.Text = isShared ? "TV- og radiomappe:" : "TV-mappe:";
            lblTvOutput.IsVisible = true;
            gridTvOutput.IsVisible = true;
            lblRadioOutput.IsVisible = !isShared;
            gridRadioOutput.IsVisible = !isShared;
        }

        private async Task CheckVersionsAsync()
        {
            // 1. APP UPDATE
            lblAppVersion.Text = "Sjekker...";
            btnAppUpdate.IsEnabled = false;

            _pendingAppUpdate = await _appUpdateService.CheckForAppUpdatesAsync();

            if (_pendingAppUpdate != null && _pendingAppUpdate.IsNewVersionAvailable)
            {
                lblAppVersion.Text = $"Ny versjon tilgjengelig ({_pendingAppUpdate.LatestVersion})";
                btnAppUpdate.Content = "Oppdater";
                btnAppUpdate.IsEnabled = true;
            }
            else if (_pendingAppUpdate?.LatestVersion == "Kunne ikke sjekke")
            {
                lblAppVersion.Text = "Kunne ikke sjekke etter ny versjon";
                btnAppUpdate.Content = "Oppdater";
                btnAppUpdate.IsEnabled = false;
            }
            else
            {
                lblAppVersion.Text = "Siste versjon installert";
                btnAppUpdate.Content = "Oppdatert";
                btnAppUpdate.IsEnabled = false;
            }

            // 2. YT-DLP UPDATE
            lblYtDlpVersion.Text = "Sjekker...";
            btnYtDlpUpdate.IsEnabled = false;

            _pendingYtDlpUpdate = await _toolUpdateService.CheckForYtDlpUpdateAsync();

            if (_pendingYtDlpUpdate != null)
            {
                if (_pendingYtDlpUpdate.CurrentVersion == "Ikke installert" || _pendingYtDlpUpdate.CurrentVersion == "Ukjent")
                {
                    lblYtDlpVersion.Text = "Mangler (Må lastes ned)";
                    btnYtDlpUpdate.Content = "Last ned";
                    btnYtDlpUpdate.IsEnabled = true;
                }
                else if (_pendingYtDlpUpdate.IsNewVersionAvailable)
                {
                    lblYtDlpVersion.Text = "Ny versjon tilgjengelig";
                    btnYtDlpUpdate.Content = "Oppdater";
                    btnYtDlpUpdate.IsEnabled = true;
                }
                else if (_pendingYtDlpUpdate.LatestVersion == "Kunne ikke sjekke")
                {
                    lblYtDlpVersion.Text = "Kunne ikke sjekke etter ny versjon";
                    btnYtDlpUpdate.Content = "Oppdater";
                    btnYtDlpUpdate.IsEnabled = false;
                }
                else
                {
                    lblYtDlpVersion.Text = "Siste versjon installert";
                    btnYtDlpUpdate.Content = "Oppdatert";
                    btnYtDlpUpdate.IsEnabled = false;
                }
            }

            // 3. FFMPEG UPDATE
            lblFfmpegVersion.Text = "Sjekker...";
            btnFfmpegUpdate.IsEnabled = false;

            _pendingFfmpegUpdate = await _ffmpegUpdateService.CheckForUpdatesAsync();
            string installedFfmpeg = await _ffmpegUpdateService.GetInstalledVersionAsync();

            if (installedFfmpeg == "Ikke installert")
            {
                lblFfmpegVersion.Text = "Mangler (Må lastes ned)";
                btnFfmpegUpdate.Content = "Last ned";
                btnFfmpegUpdate.IsEnabled = true;
            }
            else if (_pendingFfmpegUpdate != null && _pendingFfmpegUpdate.IsNewVersionAvailable)
            {
                lblFfmpegVersion.Text = "Ny versjon tilgjengelig";
                btnFfmpegUpdate.Content = "Oppdater";
                btnFfmpegUpdate.IsEnabled = true;
            }
            else if (_pendingFfmpegUpdate?.LatestVersion == "Kunne ikke sjekke")
            {
                lblFfmpegVersion.Text = "Kunne ikke sjekke etter ny versjon";
                btnFfmpegUpdate.Content = "Oppdater";
                btnFfmpegUpdate.IsEnabled = false;
            }
            else
            {
                lblFfmpegVersion.Text = "Siste versjon installert";
                btnFfmpegUpdate.Content = "Oppdatert";
                btnFfmpegUpdate.IsEnabled = false;
            }
        }

        private async void AppUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (_pendingAppUpdate == null || !_pendingAppUpdate.IsNewVersionAvailable) return;

            string promptMessage = AppUpdateService.FormatUpdatePromptMessage(_pendingAppUpdate);

            var result = await ShowMessageBoxAsync(
                promptMessage,
                $"Oppdatering tilgjengelig (v{_pendingAppUpdate.LatestVersion})",
                MessageBoxType.Question);

            if (result == MessageBoxResult.Yes)
            {
                btnAppUpdate.IsEnabled = false;
                lblAppVersion.Text = "Laster ned...";
                await _appUpdateService.PerformAppUpdateAsync(_pendingAppUpdate);
                await CheckVersionsAsync();
            }
        }

        private async void UpdateYtDlp_Click(object sender, RoutedEventArgs e)
        {
            if (_pendingYtDlpUpdate == null) return;

            btnYtDlpUpdate.IsEnabled = false;
            lblYtDlpVersion.Text = "Jobber...";

            string result = await _toolUpdateService.UpdateYtDlpAsync(_pendingYtDlpUpdate);

            await ShowMessageBoxAsync(result, "Status", MessageBoxType.Information);
            await CheckVersionsAsync();
        }

        private async void GetFfmpeg_Click(object sender, RoutedEventArgs e)
        {
            btnFfmpegUpdate.IsEnabled = false;
            lblFfmpegVersion.Text = "Jobber...";

            if (_pendingFfmpegUpdate != null && _pendingFfmpegUpdate.IsNewVersionAvailable)
            {
                var result = await ShowMessageBoxAsync($"Vil du laste ned FFmpeg ({_pendingFfmpegUpdate.LatestVersion})?\nStørrelse: ~80 MB",
                     "Oppdater FFmpeg", MessageBoxType.Question);

                if (result == MessageBoxResult.Yes)
                {
                    var progress = new Progress<string>(status => lblFfmpegVersion.Text = status);
                    try
                    {
                        var updateResult = await _ffmpegUpdateService.UpdateFfmpegAsync(_pendingFfmpegUpdate, progress);

                        if (!updateResult.Success)
                        {
                            await ShowMessageBoxAsync(updateResult.Message, "Feil", MessageBoxType.Error);
                        }
                        else if (updateResult.ChecksumVerified)
                        {
                            await ShowMessageBoxAsync(
                                $"FFmpeg er installert og oppdatert!\n\n" +
                                $"✓ SHA-256 Hash kontrollert og verifisert:\n{updateResult.Sha256}\n\n" +
                                $"Filens integritet og ekthet er bekreftet mot GitHub release checksums.",
                                "FFmpeg verifisert",
                                MessageBoxType.Information);
                        }
                        else
                        {
                            await ShowMessageBoxAsync(
                                $"FFmpeg er installert og oppdatert!\n\nBeregnet SHA-256 Hash:\n{updateResult.Sha256}",
                                "Oppdatering fullført",
                                MessageBoxType.Information);
                        }
                    }
                    catch (Exception ex)
                    {
                        await ShowMessageBoxAsync($"Feil under oppdatering: {ex.Message}", "Feil", MessageBoxType.Error);
                    }
                }
            }

            await CheckVersionsAsync();
        }

        private async void BrowseOutput_Click(object sender, RoutedEventArgs e)
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel != null)
            {
                var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {
                    Title = "Velg nedlastningsmappe",
                    AllowMultiple = false
                });

                if (folders.Count > 0)
                {
                    txtTvOutput.Text = folders[0].Path.LocalPath;
                }
            }
        }

        // NY: TV-mappe browser
        private async void BrowseTvOutput_Click(object sender, RoutedEventArgs e)
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel != null)
            {
                var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {
                    Title = chkUseSameFolder.IsChecked == true
                        ? "Velg felles nedlastningsmappe for TV og radio"
                        : "Velg TV-nedlastningsmappe",
                    AllowMultiple = false
                });

                if (folders.Count > 0)
                {
                    txtTvOutput.Text = folders[0].Path.LocalPath;
                }
            }
        }

        // NY: Radio-mappe browser
        private async void BrowseRadioOutput_Click(object sender, RoutedEventArgs e)
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel != null)
            {
                var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {
                    Title = "Velg Radio-nedlastningsmappe",
                    AllowMultiple = false
                });

                if (folders.Count > 0)
                {
                    txtRadioOutput.Text = folders[0].Path.LocalPath;
                }
            }
        }

        private void chkUseSameFolder_Click(object? sender, RoutedEventArgs e)
        {
            if (sender is CheckBox checkBox)
            {
                UpdateFolderControls(checkBox.IsChecked == true);
            }
        }

        private async void BrowseTemp_Click(object sender, RoutedEventArgs e)
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel != null)
            {
                var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {
                    Title = "Velg temp mappe",
                    AllowMultiple = false
                });

                if (folders.Count > 0)
                {
                    txtTemp.Text = folders[0].Path.LocalPath;
                }
            }
        }

        private void chkUseSystemTemp_Checked(object sender, RoutedEventArgs e) => pnlCustomTemp.IsEnabled = false;
        private void chkUseSystemTemp_Unchecked(object sender, RoutedEventArgs e) => pnlCustomTemp.IsEnabled = true;

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            // NY: Lagre TV/Radio-mapper
            _settings.TvOutputFolder = txtTvOutput.Text ?? "";
            _settings.RadioOutputFolder = txtRadioOutput.Text ?? "";
            _settings.UseSameFolderForBoth = chkUseSameFolder.IsChecked == true;

            // Legacy - for bakoverkompatibilitet
            _settings.OutputFolder = txtTvOutput.Text ?? "";

            _settings.TempFolder = txtTemp.Text ?? "";
            _settings.UseSystemTemp = chkUseSystemTemp.IsChecked == true;

            if (cmbResolution.SelectedItem is string resolution)
                _settings.DefaultResolution = resolution;

            if (cmbDefaultCodec.SelectedItem is string codec)
                _settings.DefaultCodec = codec;

            if (cmbTheme.SelectedItem is string theme)
            {
                _settings.AppTheme = theme;
                ThemeService.ApplyTheme(theme);
            }

            _settings.EnableLogging = chkEnableLog.IsChecked == true;
            if (cmbLogLevel.SelectedItem is LogLevel level) _settings.LogLevel = level;
            if (cmbDownloadLogLevel.SelectedItem is string logDetail) _settings.DownloadLogLevel = logDetail;

            AppSettings.Save(_settings);
            Close(true);
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            Close(false);
        }

        // Hjelpefunksjoner for MessageBox i Avalonia
        private async Task<MessageBoxResult> ShowMessageBoxAsync(string message, string title, MessageBoxType type)
        {
            if (type == MessageBoxType.Question)
            {
                var dialog = new Window
                {
                    Title = title,
                    Width = 400,
                    Height = 150,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    ShowInTaskbar = false,
                    CanResize = false
                };
                var panel = new StackPanel { Margin = new Avalonia.Thickness(20) };
                panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Avalonia.Thickness(0, 0, 0, 10) });
                var buttonPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                var yesButton = new Button { Content = "Ja", Margin = new Avalonia.Thickness(0, 0, 10, 0), Width = 80 };
                var noButton = new Button { Content = "Nei", Width = 80 };

                MessageBoxResult result = MessageBoxResult.No;
                yesButton.Click += (s, e) => { result = MessageBoxResult.Yes; dialog.Close(); };
                noButton.Click += (s, e) => { result = MessageBoxResult.No; dialog.Close(); };

                buttonPanel.Children.Add(yesButton); buttonPanel.Children.Add(noButton);
                panel.Children.Add(buttonPanel); dialog.Content = panel;
                await dialog.ShowDialog(this);
                return result;
            }
            else
            {
                var dialog = new Window
                {
                    Title = title,
                    Width = 400,
                    Height = 150,
                    Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Avalonia.Thickness(20) },
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    ShowInTaskbar = false,
                    CanResize = false
                };
                await dialog.ShowDialog(this);
                return MessageBoxResult.OK;
            }
        }
    }

    public enum MessageBoxType { Information, Question, Error }
    public enum MessageBoxResult { Yes, No, OK, Cancel }
}