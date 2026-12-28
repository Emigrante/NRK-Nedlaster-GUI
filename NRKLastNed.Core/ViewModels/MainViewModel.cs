using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using NRKLastNed.Core.Contracts;
using NRKLastNed.Core.Models;
using NRKLastNed.Core.Services;

namespace NRKLastNed.Core.ViewModels
{
    public class MainViewModel : INotifyPropertyChanged, IDisposable
    {
        private AppSettings _settings;
        private YtDlpService _service;
        private readonly IPlatformService _platform;
        private readonly IDialogService? _dialogService;
        private readonly AppUpdateService _appUpdateService;

        private readonly UpdateService _ytDlpUpdateService;
        private readonly FfmpegUpdateService _ffmpegUpdateService;
        private readonly IHardwareMonitorService? _hardwareMonitor;

        private double _cpuUsage;
        private double _gpuUsage;
        private double? _cpuTemperature;
        private double? _gpuTemperature;
        private bool _gpuTemperatureIsEstimate;
        private ulong _ramUsedBytes;
        private ulong _ramTotalBytes;
        private double? _encodeSpeed;
        private bool _isHardwareEncoding;

        private string _inputUrl = "";
        private ObservableCollection<DownloadItem> _downloadItems = new ObservableCollection<DownloadItem>();
        private string _statusMessage = "";
        private string _batchStatusMessage = "";
        private double _totalProgress;
        private bool _isProgressIndeterminate;
        private DownloadItem? _selectedGridItem;

        private bool _isDownloading;
        private bool _isAnalyzing;
        private CancellationTokenSource? _cts;
        private CancellationTokenSource? _analysisCts;
        private string _startButtonText = "Start nedlasting";

        private bool _isTelevision = true;
        private bool _isRadio = false;

        private string _updateNotificationText = "";
        private AppUpdateInfo? _pendingAppUpdate;

        private bool _hasAnyUpdate;
        public bool HasAnyUpdate
        {
            get => _hasAnyUpdate;
            set { _hasAnyUpdate = value; OnPropertyChanged(); }
        }

        private string _updateTooltipText = "";
        public string UpdateTooltipText
        {
            get => _updateTooltipText;
            set { _updateTooltipText = value; OnPropertyChanged(); }
        }

        public double CpuUsage
        {
            get => _cpuUsage;
            private set
            {
                if (Math.Abs(_cpuUsage - value) > 0.05)
                {
                    _cpuUsage = value;
                    OnPropertyChanged();
                }
            }
        }

        public double GpuUsage
        {
            get => _gpuUsage;
            private set
            {
                if (Math.Abs(_gpuUsage - value) > 0.05)
                {
                    _gpuUsage = value;
                    OnPropertyChanged();
                }
            }
        }

        public double? CpuTemperature
        {
            get => _cpuTemperature;
            private set
            {
                if (_cpuTemperature == value) return;
                _cpuTemperature = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CpuTemperatureText));
            }
        }

        public double? GpuTemperature
        {
            get => _gpuTemperature;
            private set
            {
                if (_gpuTemperature == value) return;
                _gpuTemperature = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(GpuTemperatureText));
            }
        }

        public bool GpuTemperatureIsEstimate
        {
            get => _gpuTemperatureIsEstimate;
            private set
            {
                if (_gpuTemperatureIsEstimate == value) return;
                _gpuTemperatureIsEstimate = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(GpuTemperatureText));
                OnPropertyChanged(nameof(GpuMeterTooltip));
            }
        }

        public string CpuTemperatureText => CpuTemperature is double t ? $"{t:0} °C" : "";
        // ≈ = brikketemperatur (integrert GPU uten egen sensor)
        public string GpuTemperatureText => GpuTemperature is double t ? $"{(GpuTemperatureIsEstimate ? "≈" : "")}{t:0} °C" : "";

        public double RamUsedPercent => _ramTotalBytes > 0 ? _ramUsedBytes * 100.0 / _ramTotalBytes : 0.0;

        public string RamText => _ramTotalBytes > 0
            ? $"{FormatGb(_ramUsedBytes)} / {FormatGb(_ramTotalBytes)} GB brukt · {FormatGb(_ramTotalBytes - _ramUsedBytes)} GB ledig"
            : "";

        // Styrer fargen på RAM-stolpen
        public string RamLoadLevel => RamUsedPercent switch
        {
            >= 90 => "Critical",
            >= 75 => "High",
            _ => "Normal"
        };

        private static string FormatGb(ulong bytes) =>
            (bytes / (1024.0 * 1024 * 1024)).ToString("0.0", System.Globalization.CultureInfo.GetCultureInfo("nb-NO"));

        private void SetMemory(ulong used, ulong total)
        {
            // Ikke tegn på nytt for småendringer
            const ulong threshold = 10UL * 1024 * 1024;
            ulong diff = used > _ramUsedBytes ? used - _ramUsedBytes : _ramUsedBytes - used;
            if (total == _ramTotalBytes && diff < threshold) return;

            _ramUsedBytes = used;
            _ramTotalBytes = total;
            OnPropertyChanged(nameof(RamUsedPercent));
            OnPropertyChanged(nameof(RamText));
            OnPropertyChanged(nameof(RamLoadLevel));
        }

        /// <summary>
        /// Rekodingshastighet (ganger sanntid) mens FFmpeg koder, ellers null.
        /// </summary>
        public double? EncodeSpeed
        {
            get => _encodeSpeed;
            private set
            {
                if (_encodeSpeed == value) return;
                _encodeSpeed = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(GpuSpeedText));
                OnPropertyChanged(nameof(CpuSpeedText));
            }
        }

        public bool IsHardwareEncoding
        {
            get => _isHardwareEncoding;
            private set
            {
                if (_isHardwareEncoding == value) return;
                _isHardwareEncoding = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(GpuSpeedText));
                OnPropertyChanged(nameof(CpuSpeedText));
            }
        }

        // Hastighet vises på måleren til den enheten som faktisk koder
        public string GpuSpeedText => EncodeSpeed is double s && IsHardwareEncoding ? FormatSpeed(s) : "";
        public string CpuSpeedText => EncodeSpeed is double s && !IsHardwareEncoding ? FormatSpeed(s) : "";

        private static string FormatSpeed(double speed) =>
            speed >= 10 ? $"x{speed:0}" : $"x{speed.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}";

        public string GpuUsageLevel
        {
            get => GpuUsageLevels.Normalize(_settings.GpuUsageLevel);
            set
            {
                string normalized = GpuUsageLevels.Normalize(value);
                if (_settings.GpuUsageLevel == normalized) return;
                _settings.GpuUsageLevel = normalized;

                // Lagre på ferske innstillinger, ellers overskrives valg gjort i nedlastingsvinduet i mellomtiden
                var saved = AppSettings.Load();
                saved.GpuUsageLevel = normalized;
                AppSettings.Save(saved);

                LogService.Log($"GPU-bruk satt til {GpuUsageLevels.Description(normalized)}", LogLevel.Info, _settings);
                RaiseGpuUsageLevelChanged();
            }
        }

        public bool IsGpuLevelLow => GpuUsageLevel == GpuUsageLevels.Low;
        public bool IsGpuLevelMedium => GpuUsageLevel == GpuUsageLevels.Medium;
        public bool IsGpuLevelHigh => GpuUsageLevel == GpuUsageLevels.High;

        public string GpuMeterLabel => $"GPU · {GpuUsageLevels.DisplayName(GpuUsageLevel)}";

        public string GpuMeterTooltip =>
            $"GPU-bruk ved rekoding: {GpuUsageLevels.Description(GpuUsageLevel)}\n" +
            "Klikk for å velge Lav / Middels / Høy.\n" +
            "Under rekoding vises hastigheten (f.eks. x8 = åtte ganger sanntid).\n" +
            "Endringen gjelder fra neste rekoding." +
            (GpuTemperatureIsEstimate
                ? "\n\n≈ Integrert GPU har ingen egen temperatursensor; viser brikketemperaturen (delt med CPU)."
                : "");

        public ICommand SetGpuUsageLevelCommand { get; }

        private void RaiseGpuUsageLevelChanged()
        {
            OnPropertyChanged(nameof(GpuUsageLevel));
            OnPropertyChanged(nameof(IsGpuLevelLow));
            OnPropertyChanged(nameof(IsGpuLevelMedium));
            OnPropertyChanged(nameof(IsGpuLevelHigh));
            OnPropertyChanged(nameof(GpuMeterLabel));
            OnPropertyChanged(nameof(GpuMeterTooltip));
        }

        private void AttachService(YtDlpService service)
        {
            service.EncodeSpeedChanged += (s, e) =>
            {
                IsHardwareEncoding = e.IsHardware;
                EncodeSpeed = e.Speed;
            };
        }

        // UI-tråden, så målingene fra bakgrunnstråden kan legges inn i én operasjon
        private readonly SynchronizationContext? _uiContext;

        // Brukes av hovedvinduet til å styre loggvinduet
        public event EventHandler? DownloadStarted;
        public event EventHandler<(string Title, int CurrentIndex, int TotalCount)>? DownloadItemStarted;
        public event EventHandler<(string status, double percent)>? DownloadItemProgress;
        public event EventHandler<ItemProgressEventArgs>? ItemDetailedProgress;
        public event EventHandler<DownloadBatchResult>? DownloadCompleted;
        public event EventHandler<string>? RawOutputReceived;

        // Installasjonsprogrammet er startet og venter på at programmet lukkes
        public event EventHandler? ExitRequested;

        public MainViewModel(IPlatformService? platform = null, IDialogService? dialogService = null)
        {
            _platform = platform ?? PlatformService.Instance;
            _dialogService = dialogService;
            _settings = AppSettings.Load();
            _service = new YtDlpService(_settings, _platform);
            AttachService(_service);
            _appUpdateService = new AppUpdateService(_platform, _dialogService);
            _ytDlpUpdateService = new UpdateService(_platform);
            _ffmpegUpdateService = new FfmpegUpdateService(_platform);

            DownloadItems = new SuspendableObservableCollection<DownloadItem>();
            _uiContext = SynchronizationContext.Current;

            AddCommand = new AsyncRelayCommand(async (o) => await AddAndAnalyzeAsync(), (o) => !IsDownloading && !IsAnalyzing);
            DownloadCommand = new AsyncRelayCommand(async (o) => await ToggleDownloadAsync());
            RemoveItemCommand = new RelayCommand((o) => RemoveItem(), (o) => SelectedGridItem != null && !IsDownloading && !IsAnalyzing);
            RemoveFinishedCommand = new RelayCommand((o) => RemoveFinishedItems(), (o) => !IsDownloading && !IsAnalyzing);
            OpenFolderCommand = new RelayCommand((o) => OpenDownloadFolder());
            ApplyUpdateCommand = new AsyncRelayCommand(async (o) => await ApplyPendingUpdateAsync());
            SetGpuUsageLevelCommand = new RelayCommand((o) => { if (o is string level) GpuUsageLevel = level; });
            OpenSupportPageCommand = new AsyncRelayCommand(async (o) => await _platform.OpenUrlAsync(SupportLinks.BuyMeACoffeeUrl));

            LogService.Log("Applikasjon startet", LogLevel.Info, _settings);

            // GPU-deteksjonen starter tre FFmpeg-prosesser som initialiserer grafikkortet.
            // Den kjøres først når den trengs (nedlasting med rekoding, eller Innstillinger),
            // i stedet for ved hver oppstart.
            _ = CheckAppUpdateSilentAsync();

            if (OperatingSystem.IsWindows())
            {
                _hardwareMonitor = new HardwareMonitorService(intervalMs: 2000);
                _hardwareMonitor.ValuesUpdated += OnHardwareSample;
                _hardwareMonitor.Start();
            }
        }

        private void OnHardwareSample(object? sender, HardwareSample sample)
        {
            // Én overgang til UI-tråden per måling i stedet for én per egenskap
            if (_uiContext != null && SynchronizationContext.Current != _uiContext)
                _uiContext.Post(static state =>
                {
                    var (vm, s) = ((MainViewModel, HardwareSample))state!;
                    vm.ApplyHardwareSample(s);
                }, (this, sample));
            else
                ApplyHardwareSample(sample);
        }

        private void ApplyHardwareSample(HardwareSample e)
        {
            CpuUsage = e.CpuUsage;
            GpuUsage = e.GpuUsage;
            CpuTemperature = e.CpuTemperature;
            GpuTemperatureIsEstimate = e.GpuTemperatureIsEstimate;
            GpuTemperature = e.GpuTemperature;
            SetMemory(e.RamUsedBytes, e.RamTotalBytes);
        }

        /// <summary>
        /// Stopper målingene midlertidig, f.eks. mens hovedvinduet er minimert og målerne ikke vises.
        /// </summary>
        public void SetHardwareMonitoringPaused(bool paused)
        {
            if (_hardwareMonitor != null)
                _hardwareMonitor.IsPaused = paused;
        }

        public AppSettings Settings => _settings;

        public bool IsTelevision
        {
            get => _isTelevision;
            set
            {
                if (_isTelevision != value)
                {
                    _isTelevision = value;
                    _isRadio = !value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsRadio));
                }
            }
        }

        public bool IsRadio
        {
            get => _isRadio;
            set
            {
                if (_isRadio != value)
                {
                    _isRadio = value;
                    _isTelevision = !value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsTelevision));
                }
            }
        }

        public string InputUrl
        {
            get => _inputUrl;
            set
            {
                _inputUrl = value;
                OnPropertyChanged();

                if (!string.IsNullOrWhiteSpace(_inputUrl))
                {
                    if (_inputUrl.Contains("radio.nrk.no", StringComparison.OrdinalIgnoreCase))
                    {
                        IsRadio = true;
                    }
                    else if (_inputUrl.Contains("tv.nrk.no", StringComparison.OrdinalIgnoreCase))
                    {
                        IsTelevision = true;
                    }
                }
            }
        }

        public ObservableCollection<DownloadItem> DownloadItems
        {
            get => _downloadItems;
            set { _downloadItems = value; OnPropertyChanged(); }
        }

        public string StatusMessage
        {
            get => _statusMessage;
            set { _statusMessage = value; OnPropertyChanged(); }
        }

        public string BatchStatusMessage
        {
            get => _batchStatusMessage;
            set { _batchStatusMessage = value; OnPropertyChanged(); }
        }

        public double TotalProgress
        {
            get => _totalProgress;
            set { _totalProgress = value; OnPropertyChanged(); }
        }

        public bool IsProgressIndeterminate
        {
            get => _isProgressIndeterminate;
            set { _isProgressIndeterminate = value; OnPropertyChanged(); }
        }

        public DownloadItem? SelectedGridItem
        {
            get => _selectedGridItem;
            set
            {
                _selectedGridItem = value;
                OnPropertyChanged();
                CommandManager.InvalidateRequerySuggested();
            }
        }

        public string UpdateNotificationText
        {
            get => _updateNotificationText;
            set { _updateNotificationText = value; OnPropertyChanged(); }
        }

        public AppUpdateInfo? PendingAppUpdate
        {
            get => _pendingAppUpdate;
            set { _pendingAppUpdate = value; OnPropertyChanged(); }
        }

        public bool IsDownloading
        {
            get => _isDownloading;
            set
            {
                _isDownloading = value;
                OnPropertyChanged();
                UpdateStartButtonText();
                CommandManager.InvalidateRequerySuggested();
            }
        }

        public bool IsAnalyzing
        {
            get => _isAnalyzing;
            set
            {
                _isAnalyzing = value;
                OnPropertyChanged();
                UpdateStartButtonText();
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private void UpdateStartButtonText()
        {
            StartButtonText = (_isDownloading || _isAnalyzing) ? "Avbryt" : "Start nedlasting";
        }

        public string StartButtonText
        {
            get => _startButtonText;
            set { _startButtonText = value; OnPropertyChanged(); }
        }

        public ICommand AddCommand { get; }
        public ICommand DownloadCommand { get; }
        public ICommand RemoveItemCommand { get; }
        public ICommand RemoveFinishedCommand { get; }
        public ICommand OpenFolderCommand { get; }
        public ICommand ApplyUpdateCommand { get; }
        public ICommand OpenSupportPageCommand { get; }

        public void RefreshSettings()
        {
            _settings = AppSettings.Load();
            _service = new YtDlpService(_settings, _platform);
            AttachService(_service);
            RaiseGpuUsageLevelChanged();
            LogService.Log("Innstillinger oppdatert", LogLevel.Info, _settings);
            // Oppdateringssjekken kalles av vinduet rett etterpå; å starte den her også ga dobbelt sett med nettkall
        }

        public async Task CheckAppUpdateSilentAsync()
        {
            try
            {
                var appUpdateTask = _appUpdateService.CheckForAppUpdatesAsync();
                var ytdlpUpdateTask = _ytDlpUpdateService.CheckForYtDlpUpdateAsync();
                var ffmpegUpdateTask = _ffmpegUpdateService.CheckForUpdatesAsync();

                await Task.WhenAll(appUpdateTask, ytdlpUpdateTask, ffmpegUpdateTask);

                var appUpdateInfo = await appUpdateTask;
                var ytdlpUpdateInfo = await ytdlpUpdateTask;
                var ffmpegUpdateInfo = await ffmpegUpdateTask;

                bool hasApp = appUpdateInfo != null && appUpdateInfo.IsNewVersionAvailable;
                bool hasYt = ytdlpUpdateInfo != null && ytdlpUpdateInfo.IsNewVersionAvailable;
                bool hasFfmpeg = ffmpegUpdateInfo != null && ffmpegUpdateInfo.IsNewVersionAvailable;

                if (hasApp || hasYt || hasFfmpeg)
                {
                    HasAnyUpdate = true;
                    var parts = new System.Collections.Generic.List<string>();
                    if (hasApp) parts.Add("Programmet");
                    if (hasYt) parts.Add("yt-dlp");
                    if (hasFfmpeg) parts.Add("FFmpeg");

                    if (parts.Count == 1)
                        UpdateTooltipText = $"Det finnes en ny versjon av {parts[0]}.\nKlikk her for å åpne innstillinger og oppdatere.";
                    else if (parts.Count == 2)
                        UpdateTooltipText = $"Det finnes ny versjon av {parts[0]} og {parts[1]}.\nKlikk her for å åpne innstillinger og oppdatere.";
                    else
                        UpdateTooltipText = "Det finnes ny versjon av Programmet, yt-dlp og FFmpeg.\nKlikk her for å åpne innstillinger og oppdatere.";
                }
                else
                {
                    HasAnyUpdate = false;
                    UpdateTooltipText = "";
                }

                if (hasApp)
                {
                    PendingAppUpdate = appUpdateInfo;
                    UpdateNotificationText = $"Ny versjon ({appUpdateInfo!.LatestVersion}) er tilgjengelig! Klikk for å oppdatere.";
                }
                else
                {
                    PendingAppUpdate = null;
                    UpdateNotificationText = "";
                }
            }
            catch { }
        }

        public async Task ApplyPendingUpdateAsync()
        {
            if (PendingAppUpdate != null)
            {
                if (_dialogService != null)
                {
                    string promptMessage = AppUpdateService.FormatUpdatePromptMessage(PendingAppUpdate);
                    bool proceed = await _dialogService.ShowConfirmationAsync(
                        promptMessage,
                        $"Oppdatering tilgjengelig (v{PendingAppUpdate.LatestVersion})");

                    if (!proceed) return;
                }

                await _appUpdateService.PerformAppUpdateAsync(PendingAppUpdate, () => ExitRequested?.Invoke(this, EventArgs.Empty));
            }
        }

        private void OpenDownloadFolder()
        {
            try
            {
                string folder = IsTelevision ? _settings.TvOutputFolder : _settings.RadioOutputFolder;
                if (_settings.UseSameFolderForBoth || string.IsNullOrEmpty(folder))
                {
                    folder = _settings.TvOutputFolder;
                }

                if (!Directory.Exists(folder))
                {
                    Directory.CreateDirectory(folder);
                }

                _platform.OpenFolder(folder);
            }
            catch (Exception ex)
            {
                LogService.Log($"Feil ved apning av nedlastingsmappe: {ex.Message}", LogLevel.Error, _settings);
            }
        }

        private void RemoveItem()
        {
            if (SelectedGridItem != null)
            {
                DownloadItems.Remove(SelectedGridItem);
                SelectedGridItem = null;
            }
        }

        private void RemoveFinishedItems()
        {
            var finished = DownloadItems.Where(i => i.Status == "Ferdig").ToList();
            if (finished.Count == 0) return;

            // Én samlet oppdatering av listen i stedet for én per element
            var suspendable = DownloadItems as SuspendableObservableCollection<DownloadItem>;
            suspendable?.Suspend();
            try
            {
                foreach (var item in finished)
                {
                    DownloadItems.Remove(item);
                }
            }
            finally
            {
                suspendable?.Resume();
            }
        }

        private async Task AddAndAnalyzeAsync()
        {
            if (string.IsNullOrWhiteSpace(InputUrl)) return;

            if (!_service.CheckTools(out string missingTool))
            {
                StatusMessage = $"Mangler nodvendig verktoy ({Path.GetFileName(missingTool)}). Sjekk Innstillinger.";
                return;
            }

            string urlToProcess = InputUrl.Trim();
            InputUrl = "";

            StatusMessage = "Analyserer URL...";
            BatchStatusMessage = "Henter oversikt over innhold...";
            TotalProgress = 0;
            IsProgressIndeterminate = true;
            _analysisCts = new CancellationTokenSource();
            var token = _analysisCts.Token;
            IsAnalyzing = true;

            try
            {
                var analysisProgress = new Progress<YtDlpService.AnalysisProgressInfo>(update =>
                {
                    if (!string.IsNullOrWhiteSpace(update.StatusMessage))
                    {
                        StatusMessage = update.StatusMessage;
                    }

                    if (!string.IsNullOrWhiteSpace(update.DetailMessage))
                    {
                        BatchStatusMessage = update.DetailMessage;
                    }

                    IsProgressIndeterminate = update.IsIndeterminate;
                    TotalProgress = update.IsIndeterminate ? 0 : update.ProgressPercent;

                    if (update.Item != null)
                    {
                        DownloadItems.Add(update.Item);
                    }
                });

                var items = await _service.AnalyzeUrlAsync(urlToProcess, analysisProgress, token);

                if (items.Count == 0)
                {
                    StatusMessage = "Fant ingen videoer pa URL.";
                    BatchStatusMessage = "";
                    TotalProgress = 0;
                    IsProgressIndeterminate = false;
                    return;
                }

                StatusMessage = $"La til {items.Count} videoer.";
                BatchStatusMessage = $"Analyse ferdig. Fant {items.Count} videoer.";
                TotalProgress = 100;
                IsProgressIndeterminate = false;
            }
            catch (OperationCanceledException)
            {
                StatusMessage = "Analyse avbrutt.";
                BatchStatusMessage = "";
                TotalProgress = 0;
                IsProgressIndeterminate = false;
            }
            catch (Exception ex)
            {
                // Feilen er allerede logget av tjenesten
                StatusMessage = $"Analyse feilet: {ex.Message}";
                BatchStatusMessage = "";
                TotalProgress = 0;
                IsProgressIndeterminate = false;
                InputUrl = urlToProcess;
            }
            finally
            {
                IsAnalyzing = false;
                _analysisCts?.Dispose();
                _analysisCts = null;
            }
        }

        private async Task ToggleDownloadAsync()
        {
            if (IsAnalyzing)
            {
                if (_analysisCts != null)
                {
                    _analysisCts.Cancel();
                    StatusMessage = "Avbryter analyse...";
                    BatchStatusMessage = "Stopper...";
                }
                return;
            }

            if (IsDownloading)
            {
                if (_cts != null)
                {
                    _cts.Cancel();
                    StatusMessage = "Avbryter...";
                    BatchStatusMessage = "Stopper...";
                }
                return;
            }

            var itemsToDownload = DownloadItems.Where(i => i.IsSelected && i.Status != "Ferdig").ToList();
            if (itemsToDownload.Count == 0)
            {
                StatusMessage = "Ingen valgte elementer a laste ned.";
                return;
            }

            if (!_service.CheckTools(out string missingTool))
            {
                StatusMessage = $"Mangler nodvendig verktoy ({Path.GetFileName(missingTool)}). Sjekk Innstillinger.";
                return;
            }

            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            IsDownloading = true;

            int totalCount = itemsToDownload.Count;
            int currentIndex = 0;
            int failedCount = 0;
            TotalProgress = 0;
            IsProgressIndeterminate = false;

            LogService.Log($"Starter batch nedlasting av {totalCount} filer", LogLevel.Info, _settings);

            DownloadStarted?.Invoke(this, EventArgs.Empty);

            try
            {
                foreach (var item in itemsToDownload)
                {
                    if (token.IsCancellationRequested) break;

                    currentIndex++;
                    BatchStatusMessage = $"Laster ned fil {currentIndex} av {totalCount}...";
                    string displayName = !string.IsNullOrEmpty(item.FileName) ? item.FileName : item.Title;
                    StatusMessage = displayName;

                    item.Status = "Laster ned...";
                    item.Progress = 0;

                    DownloadItemStarted?.Invoke(this, (displayName, currentIndex, totalCount));

                    double currentDownloadPercent = 0;
                    double currentProcessingPercent = 0;
                    int idx = currentIndex;

                    void RaiseDetailedProgress()
                    {
                        ItemDetailedProgress?.Invoke(this, new ItemProgressEventArgs
                        {
                            Status = item.Status,
                            DownloadPercent = currentDownloadPercent,
                            ProcessingPercent = currentProcessingPercent,
                            OverallPercent = item.Progress,
                            TotalBatchPercent = TotalProgress,
                            CurrentFileIndex = idx,
                            TotalFilesCount = totalCount
                        });
                    }

                    var progressText = new Progress<string>(t =>
                    {
                        // DownloadItem varsler selv; å varsle DownloadItems fikk listen til å binde på nytt
                        item.Status = t;
                        DownloadItemProgress?.Invoke(this, (item.Status, item.Progress));
                        RaiseDetailedProgress();
                    });

                    var progressPercent = new Progress<double>(p =>
                    {
                        item.Progress = p;

                        TotalProgress = ((idx - 1) * 100.0 + p) / totalCount;
                        DownloadItemProgress?.Invoke(this, (item.Status, item.Progress));
                    });

                    var downloadStepProgress = new Progress<double>(dp =>
                    {
                        currentDownloadPercent = dp;
                    });

                    var processingStepProgress = new Progress<double>(pp =>
                    {
                        currentProcessingPercent = pp;
                    });

                    var rawOutputProgress = new Progress<string>(line =>
                    {
                        RawOutputReceived?.Invoke(this, line);
                    });

                    try
                    {
                        await _service.DownloadItemAsync(item, progressText, progressPercent, rawOutputProgress, downloadStepProgress, processingStepProgress, token, currentIndex, totalCount);
                        item.Status = "Ferdig";
                        item.Progress = 100;
                        currentDownloadPercent = 100;
                        currentProcessingPercent = 100;
                        RaiseDetailedProgress();
                        DownloadItemProgress?.Invoke(this, (item.Status, item.Progress));
                    }
                    catch (OperationCanceledException)
                    {
                        item.Status = "Avbrutt";
                        RawOutputReceived?.Invoke(this, "⚠ Nedlasting avbrutt av bruker.");
                        DownloadItemProgress?.Invoke(this, (item.Status, item.Progress));
                        break;
                    }
                    catch (Exception ex)
                    {
                        failedCount++;
                        item.Status = "Feilet";
                        RawOutputReceived?.Invoke(this, $"✖ Feilet: {ex.Message}");
                        DownloadItemProgress?.Invoke(this, (item.Status, item.Progress));
                        LogService.Log($"Feil under nedlasting av {item.Title}: {ex.Message}", LogLevel.Error, _settings);
                    }
                }

                if (token.IsCancellationRequested)
                {
                    StatusMessage = "Nedlasting avbrutt av bruker.";
                    BatchStatusMessage = "";
                }
                else
                {
                    StatusMessage = failedCount == 0
                        ? "Alle nedlastinger fullført!"
                        : $"Ferdig, men {failedCount} av {totalCount} nedlastinger feilet.";
                    BatchStatusMessage = "";
                    TotalProgress = 100;
                }
            }
            finally
            {
                bool isCancelled = token.IsCancellationRequested;
                IsDownloading = false;
                _cts?.Dispose();
                _cts = null;

                DownloadCompleted?.Invoke(this, new DownloadBatchResult
                {
                    TotalCount = totalCount,
                    FailedCount = failedCount,
                    IsCancelled = isCancelled
                });
            }
        }

        public void Dispose()
        {
            _hardwareMonitor?.Dispose();

            // Avbryt pågående arbeid, ellers kjører yt-dlp og FFmpeg videre etter at programmet er lukket.
            // Kildene frigjøres av metodene som opprettet dem.
            _analysisCts?.Cancel();
            _cts?.Cancel();
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? name = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
