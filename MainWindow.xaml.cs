using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace VoxVaultMP3;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<QueueItem> _queue = new();
    private readonly List<QueueItem> _sessionItems = new();
    private readonly ToolManager _tools = new();
    private readonly YtDlpService _downloader;
    private InspectionResult? _preview;
    private CancellationTokenSource? _inspectCts;
    private CancellationTokenSource? _downloadCts;
    private CancellationTokenSource? _engineCts;
    private bool _isDownloading;
    private bool _isInstalling;
    private bool _isInspecting;
    private bool _pauseRequested;
    private bool _isPausedBetweenItems;
    private bool _restoredQueueAwaitingResume;
    private TaskCompletionSource<bool>? _resumeSignal;
    private QueueItem? _activeItem;
    private DateTime _lastActivityUtc;
    private readonly DispatcherTimer _activityTimer;
    private bool _suppressSettingEvents;
    private string _videoFormat = "mp4";
    private string _audioFormat = "mp3";
    private string _videoQuality = "1080";
    private string _audioQuality = "256K";
    private bool _hasSeenGettingStarted;
    private DateTimeOffset _firstOpenedAt = DateTimeOffset.Now;
    private bool _firstOpenedNeedsSave;

    public MainWindow()
    {
        InitializeComponent();
        _downloader = new YtDlpService(_tools);
        QueueItemsControl.ItemsSource = _queue;
        _activityTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _activityTimer.Tick += ActivityTimer_Tick;
        _activityTimer.Start();
        LoadSettings();
        RestoreQueueCheckpoint();
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_firstOpenedNeedsSave)
        {
            _firstOpenedNeedsSave = false;
            SaveSettings();
        }
        await RefreshEngineStateAsync();
        if (!_hasSeenGettingStarted) ShowGettingStartedGuide();
        else UrlTextBox.Focus();
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var shouldResumeLater = ShouldResumeAfterShutdown(
            _isDownloading,
            _downloadCts?.IsCancellationRequested == true,
            _pauseRequested,
            _restoredQueueAwaitingResume);
        _inspectCts?.Cancel();
        _downloadCts?.Cancel();
        _resumeSignal?.TrySetResult(true);
        _engineCts?.Cancel();
        _activityTimer.Stop();
        SaveSettings();
        SaveQueueCheckpoint(shouldResumeLater);
        _inspectCts?.Dispose();
        _downloadCts?.Dispose();
        _engineCts?.Dispose();
    }

    private async void InspectButton_Click(object sender, RoutedEventArgs e) => await InspectCurrentUrlAsync();

    private async void UrlTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await InspectCurrentUrlAsync();
        }
    }

    private async Task InspectCurrentUrlAsync()
    {
        if (!CanStartMediaOperation(_isDownloading, _isInstalling, _isInspecting)) return;
        HideUrlError();
        PreviewCard.Visibility = Visibility.Collapsed;
        _preview = null;

        if (!YtDlpService.TryValidateYouTubeVideoUrl(UrlTextBox.Text, out var uri, out var error))
        {
            ShowUrlError(error);
            return;
        }

        if (!_tools.IsReady)
        {
            ShowUrlError(L.T("error.engineRequired"));
            return;
        }

        _inspectCts?.Dispose();
        _inspectCts = new CancellationTokenSource();
        _isInspecting = true;
        UpdateQueueUi();
        var isPlaylist = YtDlpService.IsPlaylistUrl(uri!);
        InspectButton.Content = isPlaylist ? L.T("inspect.playlist") : L.T("inspect.video");
        StatusText.Text = isPlaylist ? L.T("status.inspectPlaylist") : L.T("status.inspectVideo");

        try
        {
            var result = await _downloader.InspectAsync(uri!.AbsoluteUri, _inspectCts.Token);
            _preview = result;
            ShowPreview(result);
            StatusText.Text = result.IsPlaylist
                ? L.T("status.playlistVerified", result.VideoCount)
                : L.T("status.videoVerified");
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = L.T("status.inspectCancelled");
        }
        catch (Exception ex)
        {
            ShowUrlError(ex.Message);
            StatusText.Text = L.T("status.inspectFailed");
        }
        finally
        {
            _isInspecting = false;
            _inspectCts?.Dispose();
            _inspectCts = null;
            InspectButton.Content = L.T("inspect");
            UpdateQueueUi();
        }
    }

    private void ShowPreview(InspectionResult result)
    {
        PreviewTitle.Text = result.Title;
        if (result.IsPlaylist)
        {
            var knownDuration = result.KnownDurationSeconds > 0
                ? L.T("preview.runtime", VideoInfo.FormatDuration(result.KnownDurationSeconds))
                : string.Empty;
            PreviewMeta.Text = L.T("preview.playlistMeta", result.Creator, result.VideoCount, knownDuration);
            PreviewChapters.Text = L.T("preview.playlistOrder");
            PreviewChapters.Foreground = (Brush)FindResource("GoodBrush");
        }
        else
        {
            var info = result.Videos[0];
            var upload = FormatUploadDate(info.UploadDate);
            PreviewMeta.Text = string.Join("  •  ", new[] { info.Creator, info.DurationText, upload }.Where(x => !string.IsNullOrWhiteSpace(x)));
            PreviewChapters.Text = info.ChapterCount > 0 ? L.T("preview.chapters", info.ChapterCount) : L.T("preview.noChapters");
            PreviewChapters.Foreground = info.ChapterCount > 0
                ? (Brush)FindResource("GoodBrush")
                : (Brush)FindResource("MutedBrush");
        }

        PreviewImage.Source = null;
        var safeThumbnail = InputSafety.SafeThumbnailUrl(result.ThumbnailUrl);
        if (Uri.TryCreate(safeThumbnail, UriKind.Absolute, out var thumbnailUri))
        {
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.UriSource = thumbnailUri;
                image.CacheOption = BitmapCacheOption.OnDemand;
                image.DecodePixelWidth = 320;
                image.EndInit();
                PreviewImage.Source = image;
            }
            catch
            {
                PreviewImage.Source = null;
            }
        }

        RefreshPreviewQueueButton();
        PreviewCard.Visibility = Visibility.Visible;
    }

    private void AddQueueButton_Click(object sender, RoutedEventArgs e)
    {
        if (_preview is null) return;
        var existingIds = _sessionItems.Select(item => item.Video.Id).ToHashSet(StringComparer.Ordinal);
        var capacity = Math.Max(0, QueueCheckpointStore.MaximumItems - _sessionItems.Count);
        var added = 0;
        foreach (var video in _preview.Videos)
        {
            if (added >= capacity) break;
            if (!existingIds.Add(video.Id)) continue;
            var item = new QueueItem { Video = video };
            _queue.Add(item);
            _sessionItems.Add(item);
            added++;
        }
        RefreshPreviewQueueButton();
        var capacityReached = _sessionItems.Count >= QueueCheckpointStore.MaximumItems &&
                              _preview.Videos.Any(video => !existingIds.Contains(video.Id));
        StatusText.Text = capacityReached
            ? L.T("status.queueLimit", QueueCheckpointStore.MaximumItems, added)
            : added == 0 ? L.T("status.allQueued")
            : _preview.IsPlaylist ? L.T("status.playlistAdded", added) : L.T("status.queued", _preview.Title);
        UpdateQueueUi();
        SaveQueueCheckpoint();
    }

    private void RemoveQueueItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: QueueItem item }) return;
        if (item.State is QueueItemState.Downloading or QueueItemState.Converting) return;
        _queue.Remove(item);
        if (item.State == QueueItemState.Queued)
        {
            item.State = QueueItemState.Cancelled;
            item.DetailText = L.T("detail.removed");
            item.HealthText = L.T("health.notScheduled");
        }
        RefreshPreviewQueueButton();
        UpdateQueueUi();
        SaveQueueCheckpoint();
    }

    private void ClearCompletedButton_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _queue.Where(x => x.IsFinished).ToList()) _queue.Remove(item);
        StatusText.Text = L.T("status.cleared");
        UpdateQueueUi();
        SaveQueueCheckpoint();
    }

    private void ResetSessionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isDownloading || !_sessionItems.Any(item => item.IsFinished)) return;
        var confirmation = MessageBox.Show(
            this,
            L.T("queue.resetConfirm"),
            L.T("queue.resetTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirmation != MessageBoxResult.Yes) return;

        var removed = QueueSessionOperations.ResetTerminalHistory(_sessionItems, _queue);
        StatusText.Text = L.T("status.sessionReset", removed);
        UpdateQueueUi();
        SaveQueueCheckpoint();
    }

    private void RetryFailedButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isDownloading) return;
        var failedItems = _queue
            .Where(item => item.State is QueueItemState.Failed or QueueItemState.Cancelled)
            .ToList();
        if (failedItems.Count == 0) return;

        foreach (var item in failedItems) _queue.Remove(item);
        for (var index = 0; index < failedItems.Count; index++)
        {
            failedItems[index].Reset();
            failedItems[index].DetailText = L.T("detail.retry");
            _queue.Insert(index, failedItems[index]);
        }

        StatusText.Text = L.T("status.retry", failedItems.Count);
        UpdateQueueUi();
        SaveQueueCheckpoint();
    }

    private void ExportLogButton_Click(object sender, RoutedEventArgs e)
    {
        if (_sessionItems.Count == 0) return;
        var timestamp = DateTimeOffset.Now;
        var dialog = new SaveFileDialog
        {
            Title = L.T("dialog.logTitle"),
            Filter = L.T("dialog.logFilter"),
            DefaultExt = ".txt",
            AddExtension = true,
            FileName = L.T("dialog.logFile", timestamp.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture)),
            InitialDirectory = Directory.Exists(OutputFolderTextBox.Text)
                ? OutputFolderTextBox.Text
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var report = ConversionLog.Create(_sessionItems.ToList(), timestamp, GetQueueRunStatus());
            File.WriteAllText(dialog.FileName, report, new System.Text.UTF8Encoding(true));
            StatusText.Text = L.T("status.logSaved", dialog.FileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, L.T("error.logSave", ex.Message),
                L.T("dialog.logTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartMediaOperation(_isDownloading, _isInstalling, _isInspecting) || !_tools.IsReady) return;
        var pending = _queue.Where(x => x.State == QueueItemState.Queued).ToList();
        if (pending.Count == 0) return;

        var options = ReadDownloadOptions();
        if (!TryNormalizeOutputFolder(options.OutputFolder, out var normalizedOutputFolder))
        {
            MessageBox.Show(this, L.T("error.folderPath"), L.T("dialog.outputFolder"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        options = options with { OutputFolder = normalizedOutputFolder };
        OutputFolderTextBox.Text = normalizedOutputFolder;
        try
        {
            Directory.CreateDirectory(options.OutputFolder);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, L.T("error.folder", ex.Message), L.T("dialog.outputFolder"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SaveSettings();
        _restoredQueueAwaitingResume = false;
        _pauseRequested = false;
        _isPausedBetweenItems = false;
        _isDownloading = true;
        _downloadCts = new CancellationTokenSource();
        SetDownloadControls(true);
        SaveQueueCheckpoint();
        var succeeded = 0;
        var failed = 0;

        foreach (var item in pending)
        {
            if (_downloadCts.IsCancellationRequested) break;
            if (!await WaitForQueueResumeAsync(_downloadCts.Token)) break;
            item.Reset();
            item.State = QueueItemState.Downloading;
            item.HealthText = L.T("health.starting");
            _activeItem = item;
            _lastActivityUtc = DateTime.UtcNow;
            QueueSummaryText.Text = L.T("queue.working", pending.IndexOf(item) + 1, pending.Count);
            StatusText.Text = L.T("status.downloading", item.Title);
            UpdateQueueDashboard();
            SaveQueueCheckpoint();

            var progress = new Progress<DownloadProgress>(value =>
            {
                item.Progress = value.Percent;
                item.DetailText = value.Detail;
                item.IsIndeterminate = value.IsIndeterminate;
                item.HealthText = L.T("health.updatedNow");
                _lastActivityUtc = DateTime.UtcNow;
                StatusText.Text = $"{StageText(value.Stage)}: {item.Title} · {value.Detail}";
                var nextState = value.Stage switch
                {
                    DownloadStage.Converting => QueueItemState.Converting,
                    DownloadStage.Finalizing => QueueItemState.Converting,
                    DownloadStage.Completed => QueueItemState.Completed,
                    DownloadStage.Skipped => QueueItemState.Skipped,
                    _ => QueueItemState.Downloading
                };
                if (item.State != nextState)
                {
                    item.State = nextState;
                    UpdateQueueDashboard();
                }
            });

            try
            {
                var result = await _downloader.DownloadAsync(item.Video, options, progress, _downloadCts.Token);
                item.Progress = 100;
                item.IsIndeterminate = false;
                item.OutputPath = result.OutputPath;
                item.RefreshOutputSizeFromDisk();
                item.State = result.WasSkipped ? QueueItemState.Skipped : QueueItemState.Completed;
                item.DetailText = result.WasSkipped ? L.T("progress.duplicate") : L.T("detail.ready", options.OutputFormat.ToUpperInvariant());
                item.HealthText = result.WasSkipped ? L.T("health.noDownload") : L.T("health.finished");
                succeeded++;
            }
            catch (OperationCanceledException)
            {
                item.State = QueueItemState.Cancelled;
                item.IsIndeterminate = false;
                item.DetailText = L.T("detail.stopped");
                item.HealthText = L.T("health.stoppedByUser");
                break;
            }
            catch (Exception ex)
            {
                item.State = QueueItemState.Failed;
                item.IsIndeterminate = false;
                item.DetailText = Shorten(InputSafety.CleanSingleLine(ex.Message, 2_000, L.T("error.generic")), 72);
                item.HealthText = L.T("health.error");
                failed++;
            }
            finally
            {
                if (ReferenceEquals(_activeItem, item)) _activeItem = null;
                UpdateQueueUi();
                SaveQueueCheckpoint();
            }
        }

        if (_downloadCts.IsCancellationRequested)
        {
            foreach (var item in pending.Where(x => x.State == QueueItemState.Queued))
            {
                item.State = QueueItemState.Cancelled;
                item.DetailText = L.T("detail.queueStopped");
                item.HealthText = L.T("health.notStarted");
            }
            StatusText.Text = L.T("status.queueCancelled");
        }
        else
        {
            StatusText.Text = failed == 0
                ? L.T("status.queueFinished", succeeded)
                : L.T("status.queueFinishedFailed", succeeded, failed);
        }

        _isDownloading = false;
        _pauseRequested = false;
        _isPausedBetweenItems = false;
        _resumeSignal = null;
        _downloadCts?.Dispose();
        _downloadCts = null;
        SetDownloadControls(false);
        UpdateQueueUi();
        SaveQueueCheckpoint();
    }

    private void PauseButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isDownloading) return;

        if (_pauseRequested)
        {
            var wasPaused = _isPausedBetweenItems;
            _pauseRequested = false;
            _resumeSignal?.TrySetResult(true);
            PauseButton.Content = L.T("queue.pause");
            StatusText.Text = wasPaused
                ? L.T("status.resuming")
                : L.T("status.pauseCancelled");
        }
        else
        {
            _pauseRequested = true;
            PauseButton.Content = L.T("queue.resume");
            StatusText.Text = _activeItem is null
                ? L.T("status.pausing")
                : L.T("status.pauseRequested");
        }

        SaveQueueCheckpoint();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        CancelButton.IsEnabled = false;
        StatusText.Text = L.T("status.stopping");
        _pauseRequested = false;
        _resumeSignal?.TrySetResult(true);
        _downloadCts?.Cancel();
        SaveQueueCheckpoint();
    }

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = L.T("dialog.folder"),
            InitialDirectory = Directory.Exists(OutputFolderTextBox.Text)
                ? OutputFolderTextBox.Text
                : Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)
        };
        if (dialog.ShowDialog(this) == true)
        {
            OutputFolderTextBox.Text = dialog.FolderName;
            SaveSettings();
        }
    }

    private void OpenOutputFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!TryNormalizeOutputFolder(OutputFolderTextBox.Text, out var folder))
                throw new InvalidOperationException(L.T("error.folderPath"));
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, L.T("folder.open"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        if (AboutOverlay.Visibility == Visibility.Visible)
        {
            AboutOverlay.Visibility = Visibility.Collapsed;
            e.Handled = true;
        }
        else if (GettingStartedOverlay.Visibility == Visibility.Visible)
        {
            DismissGettingStartedGuide();
            e.Handled = true;
        }
    }

    private void LaunchOutput_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: QueueItem item }) return;
        if (!QueueItem.IsSupportedMediaPath(item.OutputPath))
        {
            MessageBox.Show(this, L.T("output.unsafe"), L.T("app.title"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var resolvedPath = ResolveItemOutputPath(item);
        if (resolvedPath is null || !File.Exists(resolvedPath))
        {
            MessageBox.Show(this, L.T("output.missing"), L.T("app.title"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(resolvedPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, L.T("app.title"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenItemFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: QueueItem item }) return;
        try
        {
            var resolvedPath = ResolveItemOutputPath(item);
            var folder = Path.GetDirectoryName(resolvedPath ?? item.OutputPath);
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                MessageBox.Show(this, L.T("output.missing"), L.T("folder.open"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, L.T("folder.open"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private string? ResolveItemOutputPath(QueueItem item)
    {
        var reportedPath = item.OutputPath;
        if (!QueueItem.IsSupportedMediaPath(reportedPath)) return null;

        var format = Path.GetExtension(reportedPath!).TrimStart('.');
        var recordedFolder = Path.GetDirectoryName(reportedPath);
        var resolvedPath = OutputPathResolver.Resolve(recordedFolder, item.Video.Id, format, reportedPath)
            ?? OutputPathResolver.Resolve(OutputFolderTextBox.Text, item.Video.Id, format, reportedPath);
        if (resolvedPath is null || string.Equals(resolvedPath, reportedPath, StringComparison.Ordinal))
            return resolvedPath;

        item.OutputPath = resolvedPath;
        item.RefreshOutputSizeFromDisk();
        SaveQueueCheckpoint();
        return resolvedPath;
    }

    private void HelpButton_Click(object sender, RoutedEventArgs e) => ShowGettingStartedGuide();

    private void AboutButton_Click(object sender, RoutedEventArgs e) => ShowAbout();

    private void AboutCloseButton_Click(object sender, RoutedEventArgs e)
    {
        AboutOverlay.Visibility = Visibility.Collapsed;
        UrlTextBox.Focus();
    }

    private void GuideDismissButton_Click(object sender, RoutedEventArgs e) => DismissGettingStartedGuide();

    private void GuidePrimaryButton_Click(object sender, RoutedEventArgs e)
    {
        var setupRequired = !_tools.IsReady;
        DismissGettingStartedGuide();
        if (setupRequired) EngineButton_Click(EngineButton, new RoutedEventArgs());
        else UrlTextBox.Focus();
    }

    private void ShowGettingStartedGuide()
    {
        AboutOverlay.Visibility = Visibility.Collapsed;
        ApplyGuideLanguage();
        GettingStartedOverlay.Visibility = Visibility.Visible;
        GuidePrimaryButton.Focus();
    }

    private void DismissGettingStartedGuide()
    {
        GettingStartedOverlay.Visibility = Visibility.Collapsed;
        _hasSeenGettingStarted = true;
        SaveSettings();
        UrlTextBox.Focus();
    }

    private void ApplyGuideLanguage()
    {
        HelpButton.Content = L.T("help.button");
        GuideTitleText.Text = L.T("guide.title");
        GuideIntroText.Text = L.T("guide.intro");
        GuideStep1TitleText.Text = L.T("guide.step1Title");
        GuideStep1BodyText.Text = L.T("guide.step1Body");
        GuideStep2TitleText.Text = L.T("guide.step2Title");
        GuideStep2BodyText.Text = L.T("guide.step2Body");
        GuideStep3TitleText.Text = L.T("guide.step3Title");
        GuideStep3BodyText.Text = L.T("guide.step3Body");
        GuideNoteText.Text = L.T("guide.note");
        GuideDismissButton.Content = L.T("guide.later");
        GuidePrimaryButton.Content = L.T(_tools.IsReady ? "guide.ready" : "guide.setup");
    }

    private void ShowAbout()
    {
        GettingStartedOverlay.Visibility = Visibility.Collapsed;
        ApplyAboutLanguage();
        AboutOverlay.Visibility = Visibility.Visible;
        AboutCloseButton.Focus();
    }

    private void ApplyAboutLanguage()
    {
        AboutButton.Content = L.T("about.button");
        AboutTitleText.Text = L.T("about.title");
        AboutAuthorLabelText.Text = L.T("about.authorLabel");
        AboutAuthorValueText.Text = L.T("about.author");
        AboutVersionLabelText.Text = L.T("about.versionLabel");
        AboutVersionValueText.Text = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "2.2.2";
        AboutFirstOpenedLabelText.Text = L.T("about.firstOpenedLabel");
        AboutFirstOpenedValueText.Text = _firstOpenedAt.ToLocalTime().ToString(
            L.Current == AppLanguage.Korean ? "yyyy년 M월 d일 HH:mm" : "MMM d, yyyy h:mm tt", L.Culture);
        AboutFirstOpenedNoteText.Text = L.T("about.firstOpenedNote");
        AboutDataLabelText.Text = L.T("about.dataLabel");
        AboutDataValueText.Text = SettingsStore.DataDirectory;
        AboutCloseButton.Content = L.T("about.close");
    }

    private async void EngineButton_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartMediaOperation(_isDownloading, _isInstalling, _isInspecting)) return;
        _isInstalling = true;
        _engineCts = new CancellationTokenSource();
        UpdateQueueUi();
        EngineButton.Content = L.T("engine.working");
        EngineProgressBar.Visibility = Visibility.Visible;
        EngineProgressText.Visibility = Visibility.Visible;
        EngineStatusText.Text = L.T("engine.installing");
        EngineDot.Fill = (Brush)FindResource("AccentBrush");

        var progress = new Progress<ToolInstallProgress>(value =>
        {
            EngineProgressBar.Value = value.Percent;
            EngineProgressText.Text = value.Message;
            StatusText.Text = value.Message;
        });

        try
        {
            await _tools.InstallOrUpdateAsync(progress, _engineCts.Token);
            StatusText.Text = L.T("engine.installed");
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = L.T("engine.cancelled");
        }
        catch (Exception ex)
        {
            StatusText.Text = L.T("engine.failed");
            MessageBox.Show(this, L.T("error.engineSetup", ex.Message),
                L.T("dialog.engine"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _isInstalling = false;
            _engineCts?.Dispose();
            _engineCts = null;
            EngineProgressBar.Visibility = Visibility.Collapsed;
            EngineProgressText.Visibility = Visibility.Collapsed;
            await RefreshEngineStateAsync();
        }
    }

    private async Task RefreshEngineStateAsync()
    {
        if (_tools.IsReady)
        {
            EngineDot.Fill = (Brush)FindResource("GoodBrush");
            EngineStatusText.Text = L.T("engine.ready");
            EngineDetailText.Text = await _tools.GetVersionSummaryAsync();
            EngineButton.Content = L.T("engine.update");
        }
        else
        {
            EngineDot.Fill = (Brush)FindResource("DangerBrush");
            EngineStatusText.Text = L.T("engine.required");
            EngineDetailText.Text = L.T("engine.oneTime", _tools.MissingToolsDescription);
            EngineButton.Content = L.T("engine.setup");
        }

        UpdateQueueUi();
    }

    private void SetDownloadControls(bool running)
    {
        StartButton.IsEnabled = false;
        PauseButton.IsEnabled = running;
        PauseButton.Content = _pauseRequested ? L.T("queue.resume") : L.T("queue.pause");
        CancelButton.IsEnabled = running;
        InspectButton.IsEnabled = !running && !_isInstalling && !_isInspecting;
        if (running) AddQueueButton.IsEnabled = false;
        else RefreshPreviewQueueButton();
        ClearCompletedButton.IsEnabled = _queue.Any(x => x.IsFinished);
        ResetSessionButton.IsEnabled = !running && _sessionItems.Any(item => item.IsFinished);
        ExportLogButton.IsEnabled = _sessionItems.Count > 0;
        RetryFailedButton.IsEnabled = !running && _queue.Any(item => item.State is QueueItemState.Failed or QueueItemState.Cancelled);
        EngineButton.IsEnabled = !running && !_isInstalling && !_isInspecting;
        OutputFolderTextBox.IsEnabled = !running;
        LanguageComboBox.IsEnabled = !running;
        VideoRadioButton.IsEnabled = !running;
        AudioRadioButton.IsEnabled = !running;
        FormatComboBox.IsEnabled = !running;
        QualityComboBox.IsEnabled = !running && !(AudioRadioButton.IsChecked == true && CurrentFormat() == "wav");
        MetadataCheckBox.IsEnabled = !running;
        ThumbnailCheckBox.IsEnabled = !running && !(AudioRadioButton.IsChecked == true && CurrentFormat() == "wav");
        ChaptersCheckBox.IsEnabled = !running && AudioRadioButton.IsChecked == true;
        SidecarsCheckBox.IsEnabled = !running;
    }

    private void UpdateQueueUi()
    {
        var canStartMediaOperation = CanStartMediaOperation(_isDownloading, _isInstalling, _isInspecting);
        QueueCountText.Text = _queue.Count.ToString(CultureInfo.InvariantCulture);
        EmptyQueueText.Visibility = _queue.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearCompletedButton.IsEnabled = _queue.Any(x => x.IsFinished);
        ResetSessionButton.IsEnabled = !_isDownloading && _sessionItems.Any(item => item.IsFinished);
        ExportLogButton.IsEnabled = _sessionItems.Count > 0;
        RetryFailedButton.IsEnabled = !_isDownloading && _queue.Any(item => item.State is QueueItemState.Failed or QueueItemState.Cancelled);
        UpdateQueueDashboard();
        var pending = _queue.Count(x => x.State == QueueItemState.Queued);
        if (_restoredQueueAwaitingResume && !_isDownloading && pending == 0)
            _restoredQueueAwaitingResume = false;
        StartButton.IsEnabled = canStartMediaOperation && _tools.IsReady && pending > 0;
        InspectButton.IsEnabled = canStartMediaOperation;
        EngineButton.IsEnabled = canStartMediaOperation;
        LanguageComboBox.IsEnabled = !_isDownloading && !_isInstalling;
        StartButton.Content = pending > 0
            ? _restoredQueueAwaitingResume ? L.T("queue.resumeSaved", pending) : L.T("queue.downloadCount", pending)
            : L.T("queue.download");
        if (!_isDownloading)
        {
            QueueSummaryText.Text = _queue.Count == 0
                ? L.T("queue.ready")
                : _restoredQueueAwaitingResume ? L.T("queue.recovered", pending) : L.T("queue.readyCount", pending);
        }
    }

    private void UpdateQueueDashboard()
    {
        var statistics = QueueStatistics.From(_sessionItems);
        OverallProgressText.Text = statistics.ProgressText;
        OverallPercentText.Text = $"{statistics.CompletionPercent:0}%";
        OverallProgressBar.Value = statistics.CompletionPercent;
        QueueBreakdownText.Text = statistics.BreakdownText;
    }

    private void RefreshPreviewQueueButton()
    {
        if (_preview is null)
        {
            AddQueueButton.IsEnabled = false;
            AddQueueButton.Content = L.T("queue.add");
            return;
        }

        var queuedIds = _sessionItems.Select(item => item.Video.Id).ToHashSet(StringComparer.Ordinal);
        var remaining = _preview.Videos.Count(video => !queuedIds.Contains(video.Id));
        var hasCapacity = _sessionItems.Count < QueueCheckpointStore.MaximumItems;
        AddQueueButton.IsEnabled = !_isDownloading && remaining > 0 && hasCapacity;
        AddQueueButton.Content = !hasCapacity
            ? L.T("queue.full", QueueCheckpointStore.MaximumItems)
            : remaining == 0
            ? L.T("queue.already")
            : _preview.IsPlaylist ? L.T("queue.addPlaylist", remaining) : L.T("queue.add");
    }

    private void ActivityTimer_Tick(object? sender, EventArgs e)
    {
        if (_activeItem is null || _activeItem.State is not (QueueItemState.Downloading or QueueItemState.Converting)) return;
        var quietFor = DateTime.UtcNow - _lastActivityUtc;
        _activeItem.HealthText = quietFor.TotalSeconds switch
        {
            < 5 => L.T("health.updatedNow"),
            < 20 => L.T("health.updatedAgo", (int)quietFor.TotalSeconds),
            < 90 => L.T("health.stillWorking", (int)quietFor.TotalSeconds),
            _ => L.T("health.possiblyStalled", FormatQuietTime(quietFor))
        };
    }

    private async Task<bool> WaitForQueueResumeAsync(CancellationToken cancellationToken)
    {
        if (!_pauseRequested) return !cancellationToken.IsCancellationRequested;

        _isPausedBetweenItems = true;
        _resumeSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        QueueSummaryText.Text = L.T("queue.pausedBetween");
        StatusText.Text = L.T("status.pausedSafe");
        PauseButton.Content = L.T("queue.resume");
        SaveQueueCheckpoint();

        try
        {
            await _resumeSignal.Task.WaitAsync(cancellationToken);
            return !cancellationToken.IsCancellationRequested;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            _isPausedBetweenItems = false;
            _resumeSignal = null;
        }
    }

    private void RestoreQueueCheckpoint()
    {
        var checkpoint = QueueCheckpointStore.Load();
        if (checkpoint is null || checkpoint.Items.Count == 0) return;

        var restored = QueueCheckpointStore.Materialize(checkpoint);
        foreach (var saved in restored.Items)
        {
            _sessionItems.Add(saved.Item);
        }
        foreach (var saved in restored.Items.Where(item => item.Visible).OrderBy(item => item.VisibleOrder))
            _queue.Add(saved.Item);

        _restoredQueueAwaitingResume = restored.RequiresResume;
        UpdateQueueUi();
        if (_restoredQueueAwaitingResume)
            StatusText.Text = L.T("status.recoveredInterrupted");
        else if (_queue.Count > 0)
            StatusText.Text = L.T("status.restored");
    }

    private void SaveQueueCheckpoint(bool? requiresResume = null)
    {
        try
        {
            QueueCheckpointStore.Save(
                _sessionItems,
                _queue,
                requiresResume ?? (_isDownloading || _pauseRequested || _restoredQueueAwaitingResume));
        }
        catch
        {
            // Queue persistence is best-effort; a download must not fail because a checkpoint cannot be written.
        }
    }

    private string GetQueueRunStatus()
    {
        if (_isPausedBetweenItems) return L.T("run.paused");
        if (_pauseRequested) return L.T("run.pauseRequested");
        if (_isDownloading) return L.T("run.running");
        if (_restoredQueueAwaitingResume) return L.T("run.recovered");
        return L.T("run.idle");
    }

    private DownloadOptions ReadDownloadOptions()
    {
        RememberCurrentSelections();
        var mediaKind = VideoRadioButton.IsChecked == true ? MediaKind.Video : MediaKind.Audio;
        var format = mediaKind == MediaKind.Video ? _videoFormat : _audioFormat;
        return new DownloadOptions(
            OutputFolderTextBox.Text,
            mediaKind,
            format,
            _videoQuality,
            _audioQuality,
            MetadataCheckBox.IsChecked == true,
            ThumbnailCheckBox.IsChecked == true,
            ChaptersCheckBox.IsChecked == true,
            SidecarsCheckBox.IsChecked == true);
    }

    private void LoadSettings()
    {
        var settings = SettingsStore.Load();
        _suppressSettingEvents = true;
        L.SetLanguage(string.Equals(settings.Language, "en-US", StringComparison.OrdinalIgnoreCase)
            ? AppLanguage.English
            : AppLanguage.Korean);
        LanguageComboBox.Items.Clear();
        LanguageComboBox.Items.Add(new ComboBoxItem { Tag = "ko-KR", Content = "한국어" });
        LanguageComboBox.Items.Add(new ComboBoxItem { Tag = "en-US", Content = "English" });
        LanguageComboBox.SelectedIndex = L.Current == AppLanguage.Korean ? 0 : 1;

        OutputFolderTextBox.Text = NormalizeOutputFolder(settings.OutputFolder);
        _videoFormat = NormalizeChoice(settings.VideoFormat, new[] { "mp4", "mkv", "webm" }, "mp4");
        _audioFormat = NormalizeChoice(settings.AudioFormat, new[] { "mp3", "m4a", "opus", "wav" }, "mp3");
        if (string.Equals(settings.MediaKind, "Audio", StringComparison.OrdinalIgnoreCase) &&
            new[] { "mp3", "m4a", "opus", "wav" }.Contains(settings.OutputFormat, StringComparer.OrdinalIgnoreCase))
            _audioFormat = settings.OutputFormat.ToLowerInvariant();
        else if (new[] { "mp4", "mkv", "webm" }.Contains(settings.OutputFormat, StringComparer.OrdinalIgnoreCase))
            _videoFormat = settings.OutputFormat.ToLowerInvariant();
        _videoQuality = NormalizeChoice(settings.VideoQuality, new[] { "best", "2160", "1440", "1080", "720" }, "1080");
        _audioQuality = NormalizeChoice(settings.AudioQuality, new[] { "128K", "192K", "256K", "320K" }, "256K");
        var audioMode = string.Equals(settings.MediaKind, "Audio", StringComparison.OrdinalIgnoreCase);
        VideoRadioButton.IsChecked = !audioMode;
        AudioRadioButton.IsChecked = audioMode;
        PopulateFormatOptions(audioMode ? MediaKind.Audio : MediaKind.Video);
        PopulateQualityOptions(audioMode ? MediaKind.Audio : MediaKind.Video);
        MetadataCheckBox.IsChecked = settings.EmbedMetadata;
        ThumbnailCheckBox.IsChecked = settings.EmbedThumbnail;
        ChaptersCheckBox.IsChecked = settings.SplitChapters;
        SidecarsCheckBox.IsChecked = settings.SaveSidecars;
        _hasSeenGettingStarted = settings.HasSeenGettingStarted;
        var now = DateTimeOffset.Now;
        var storedFirstOpen = settings.FirstOpenedAt;
        var firstOpenIsValid = storedFirstOpen is { Year: >= 2000 } && storedFirstOpen <= now.AddDays(1);
        _firstOpenedNeedsSave = !firstOpenIsValid;
        _firstOpenedAt = firstOpenIsValid ? storedFirstOpen!.Value : now;
        _suppressSettingEvents = false;
        ApplyLanguage();
        UpdateModeOptions();
    }

    private void SaveSettings()
    {
        try
        {
            var options = ReadDownloadOptions();
            SettingsStore.Save(new AppSettings
            {
                OutputFolder = options.OutputFolder,
                Language = L.Current == AppLanguage.Korean ? "ko-KR" : "en-US",
                MediaKind = options.MediaKind.ToString(),
                OutputFormat = options.OutputFormat,
                VideoFormat = _videoFormat,
                AudioFormat = _audioFormat,
                VideoQuality = _videoQuality,
                AudioQuality = _audioQuality,
                Quality = _audioQuality,
                EmbedMetadata = options.EmbedMetadata,
                EmbedThumbnail = options.EmbedThumbnail,
                SplitChapters = options.SplitChapters,
                SaveSidecars = options.SaveSidecars,
                HasSeenGettingStarted = _hasSeenGettingStarted,
                FirstOpenedAt = _firstOpenedAt
            });
        }
        catch
        {
            // Settings persistence is helpful but not critical to downloads.
        }
    }

    private void LanguageComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSettingEvents || LanguageComboBox.SelectedItem is not ComboBoxItem item) return;
        L.SetLanguage(string.Equals(item.Tag?.ToString(), "en-US", StringComparison.OrdinalIgnoreCase)
            ? AppLanguage.English
            : AppLanguage.Korean);
        ApplyLanguage();
        SaveSettings();
        _ = RefreshEngineStateAsync();
    }

    private void MediaKind_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingEvents || !IsLoaded) return;
        RememberCurrentSelections();
        var kind = VideoRadioButton.IsChecked == true ? MediaKind.Video : MediaKind.Audio;
        _suppressSettingEvents = true;
        PopulateFormatOptions(kind);
        PopulateQualityOptions(kind);
        _suppressSettingEvents = false;
        ApplyLanguage();
        UpdateModeOptions();
        SaveSettings();
    }

    private void FormatComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSettingEvents || !IsLoaded) return;
        RememberCurrentSelections();
        UpdateModeOptions();
        SaveSettings();
    }

    private void QualityComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSettingEvents || !IsLoaded) return;
        RememberCurrentSelections();
        SaveSettings();
    }

    private void PopulateFormatOptions(MediaKind kind)
    {
        var selected = kind == MediaKind.Video ? _videoFormat : _audioFormat;
        var values = kind == MediaKind.Video
            ? new[] { "mp4", "mkv", "webm" }
            : new[] { "mp3", "m4a", "opus", "wav" };
        FormatComboBox.Items.Clear();
        foreach (var value in values)
            FormatComboBox.Items.Add(new ComboBoxItem { Tag = value, Content = L.T($"format.{value}") });
        SelectTaggedItem(FormatComboBox, selected);
    }

    private void PopulateQualityOptions(MediaKind kind)
    {
        var selected = kind == MediaKind.Video ? _videoQuality : _audioQuality;
        var values = kind == MediaKind.Video
            ? new[] { "best", "2160", "1440", "1080", "720" }
            : new[] { "128K", "192K", "256K", "320K" };
        QualityComboBox.Items.Clear();
        foreach (var value in values)
        {
            var key = kind == MediaKind.Video ? $"quality.{value}" : $"quality.{value[..3]}";
            QualityComboBox.Items.Add(new ComboBoxItem { Tag = value, Content = L.T(key) });
        }
        SelectTaggedItem(QualityComboBox, selected);
    }

    private void RememberCurrentSelections()
    {
        var format = CurrentFormat();
        var quality = (QualityComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        if (new[] { "mp4", "mkv", "webm" }.Contains(format, StringComparer.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(format)) _videoFormat = format;
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(format)) _audioFormat = format;
        }
        if (!string.IsNullOrWhiteSpace(quality) && quality.EndsWith('K'))
        {
            if (!string.IsNullOrWhiteSpace(quality)) _audioQuality = quality;
        }
        else if (!string.IsNullOrWhiteSpace(quality)) _videoQuality = quality;
    }

    private string CurrentFormat() =>
        (FormatComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString()?.ToLowerInvariant()
        ?? (VideoRadioButton.IsChecked == true ? _videoFormat : _audioFormat);

    private void UpdateModeOptions()
    {
        var audio = AudioRadioButton.IsChecked == true;
        var wav = audio && CurrentFormat() == "wav";
        QualityLabelText.Text = L.T(audio ? "quality.audioLabel" : "quality.label");
        QualityComboBox.IsEnabled = !_isDownloading && !wav;
        QualityHelpText.Visibility = wav ? Visibility.Visible : Visibility.Collapsed;
        ThumbnailCheckBox.Content = L.T(audio ? "options.thumbnail" : "options.thumbnailVideo");
        ThumbnailCheckBox.IsEnabled = !_isDownloading && !wav;
        ChaptersCheckBox.IsEnabled = !_isDownloading && audio;
    }

    private void ApplyLanguage()
    {
        Title = L.T("app.title");
        HeaderSubtitleText.Text = L.T("header.subtitle");
        LanguageLabelText.Text = L.T("language.label");
        AddHeadingText.Text = L.T("add.heading");
        AddHelpText.Text = L.T("add.help");
        InspectButton.Content = L.T("inspect");
        QueueHeadingText.Text = L.T("queue.heading");
        RetryFailedButton.Content = L.T("queue.prioritize");
        ExportLogButton.Content = L.T("queue.saveLog");
        ClearCompletedButton.Content = L.T("queue.clear");
        ResetSessionButton.Content = L.T("queue.resetTotals");
        EmptyQueueText.Text = L.T("queue.empty");
        PauseButton.Content = _pauseRequested ? L.T("queue.resume") : L.T("queue.pause");
        CancelButton.Content = L.T("queue.cancel");
        SettingsHeadingText.Text = L.T("settings.heading");
        FolderLabelText.Text = L.T("folder.label");
        BrowseButton.Content = L.T("folder.browse");
        MediaKindLabelText.Text = L.T("type.label");
        VideoRadioButton.Content = L.T("type.video");
        VideoHelpText.Text = L.T("type.videoHelp");
        AudioRadioButton.Content = L.T("type.audio");
        AudioHelpText.Text = L.T("type.audioHelp");
        FormatLabelText.Text = L.T("format.label");
        OptionsLabelText.Text = L.T("options.label");
        MetadataCheckBox.Content = L.T("options.metadata");
        ChaptersCheckBox.Content = L.T("options.chapters");
        SidecarsCheckBox.Content = L.T("options.sidecars");
        DuplicateHelpText.Text = L.T("duplicate.help");
        EngineHeadingText.Text = L.T("engine.heading");
        LegalText.Text = L.T("legal");
        OpenOutputFolderButton.Content = L.T("folder.open");
        QualityHelpText.Text = L.T("quality.notApplicable");
        ApplyGuideLanguage();
        ApplyAboutLanguage();

        var kind = VideoRadioButton.IsChecked == true ? MediaKind.Video : MediaKind.Audio;
        _suppressSettingEvents = true;
        PopulateFormatOptions(kind);
        PopulateQualityOptions(kind);
        _suppressSettingEvents = false;
        foreach (var item in _sessionItems) item.RefreshLocalizedText();
        if (_preview is not null) ShowPreview(_preview);
        UpdateModeOptions();
        UpdateQueueUi();
    }

    private static void SelectTaggedItem(ComboBox comboBox, string selected)
    {
        comboBox.SelectedItem = comboBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => string.Equals(item.Tag?.ToString(), selected, StringComparison.OrdinalIgnoreCase));
        if (comboBox.SelectedItem is null && comboBox.Items.Count > 0) comboBox.SelectedIndex = 0;
    }

    private static string NormalizeChoice(string? value, IReadOnlyCollection<string> choices, string fallback) =>
        choices.FirstOrDefault(choice => string.Equals(choice, value, StringComparison.OrdinalIgnoreCase)) ?? fallback;

    internal static bool CanStartMediaOperation(bool isDownloading, bool isInstalling, bool isInspecting) =>
        !isDownloading && !isInstalling && !isInspecting;

    internal static bool ShouldResumeAfterShutdown(
        bool isDownloading,
        bool cancellationRequested,
        bool pauseRequested,
        bool restoredQueueAwaitingResume) =>
        (isDownloading && !cancellationRequested) || pauseRequested || restoredQueueAwaitingResume;

    private static string NormalizeOutputFolder(string? value)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(value) && Path.IsPathFullyQualified(value)) return Path.GetFullPath(value);
        }
        catch
        {
            // Fall back to the safe per-user default below.
        }
        return new AppSettings().OutputFolder;
    }

    private static bool TryNormalizeOutputFolder(string? value, out string normalized)
    {
        normalized = string.Empty;
        try
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 32_767 || !Path.IsPathFullyQualified(value)) return false;
            normalized = Path.GetFullPath(value);
            return !normalized.StartsWith(@"\\?\", StringComparison.Ordinal) &&
                   !normalized.StartsWith(@"\\.\", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static string StageText(DownloadStage stage) => stage switch
    {
        DownloadStage.Converting => L.T("stage.converting"),
        DownloadStage.Finalizing => L.T("stage.finalizing"),
        DownloadStage.Completed => L.T("stage.completed"),
        DownloadStage.Skipped => L.T("stage.skipped"),
        _ => L.T("stage.downloading")
    };

    private void ShowUrlError(string message)
    {
        UrlErrorText.Text = message;
        UrlErrorText.Visibility = Visibility.Visible;
    }

    private void HideUrlError() => UrlErrorText.Visibility = Visibility.Collapsed;

    private static string FormatUploadDate(string? value)
    {
        return DateTime.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.ToString(L.Current == AppLanguage.Korean ? "yyyy년 M월 d일" : "MMM d, yyyy", L.Culture)
            : string.Empty;
    }

    private static string Shorten(string value, int max) => value.Length <= max ? value : value[..(max - 1)] + "…";

    private static string FormatQuietTime(TimeSpan value) => value.TotalMinutes >= 1
        ? L.T("time.minuteSecond", (int)value.TotalMinutes, value.Seconds)
        : L.T("time.second", value.Seconds);
}
