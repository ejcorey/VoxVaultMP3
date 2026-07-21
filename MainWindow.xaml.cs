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
    private bool _pauseRequested;
    private bool _isPausedBetweenItems;
    private bool _restoredQueueAwaitingResume;
    private TaskCompletionSource<bool>? _resumeSignal;
    private QueueItem? _activeItem;
    private DateTime _lastActivityUtc;
    private readonly DispatcherTimer _activityTimer;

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
        await RefreshEngineStateAsync();
        UrlTextBox.Focus();
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var shouldResumeLater = _isDownloading || _pauseRequested || _restoredQueueAwaitingResume;
        _inspectCts?.Cancel();
        _downloadCts?.Cancel();
        _resumeSignal?.TrySetResult(true);
        _engineCts?.Cancel();
        _activityTimer.Stop();
        SaveSettings();
        SaveQueueCheckpoint(shouldResumeLater);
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
            ShowUrlError("Set up the media engine in the right-hand panel, then inspect this URL.");
            return;
        }

        _inspectCts?.Cancel();
        _inspectCts = new CancellationTokenSource();
        InspectButton.IsEnabled = false;
        var isPlaylist = YtDlpService.IsPlaylistUrl(uri!);
        InspectButton.Content = isPlaylist ? "Reading playlist…" : "Inspecting…";
        StatusText.Text = isPlaylist ? "Reading the playlist and its video order…" : "Reading video details from the URL…";

        try
        {
            var result = await _downloader.InspectAsync(uri!.AbsoluteUri, _inspectCts.Token);
            _preview = result;
            ShowPreview(result);
            StatusText.Text = result.IsPlaylist
                ? $"Playlist verified · {result.VideoCount} available video(s) found."
                : "Video verified. Add it to the queue when ready.";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Inspection cancelled";
        }
        catch (Exception ex)
        {
            ShowUrlError(ex.Message);
            StatusText.Text = "Could not inspect that URL";
        }
        finally
        {
            InspectButton.IsEnabled = true;
            InspectButton.Content = "Inspect URL";
        }
    }

    private void ShowPreview(InspectionResult result)
    {
        PreviewTitle.Text = result.Title;
        if (result.IsPlaylist)
        {
            var knownDuration = result.KnownDurationSeconds > 0 ? $" · {VideoInfo.FormatDuration(result.KnownDurationSeconds)} known runtime" : string.Empty;
            PreviewMeta.Text = $"{result.Creator} · {result.VideoCount} available videos{knownDuration}";
            PreviewChapters.Text = "Playlist order detected · downloads will run one by one";
            PreviewChapters.Foreground = (Brush)FindResource("GoodBrush");
        }
        else
        {
            var info = result.Videos[0];
            var upload = FormatUploadDate(info.UploadDate);
            PreviewMeta.Text = string.Join("  •  ", new[] { info.Creator, info.DurationText, upload }.Where(x => !string.IsNullOrWhiteSpace(x)));
            PreviewChapters.Text = info.ChapterCount > 0 ? $"{info.ChapterCount} chapters detected" : "No chapters detected";
            PreviewChapters.Foreground = info.ChapterCount > 0
                ? (Brush)FindResource("GoodBrush")
                : (Brush)FindResource("MutedBrush");
        }

        PreviewImage.Source = null;
        if (Uri.TryCreate(result.ThumbnailUrl, UriKind.Absolute, out var thumbnailUri))
        {
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.UriSource = thumbnailUri;
                image.CacheOption = BitmapCacheOption.OnDemand;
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
        var existingIds = _queue.Select(item => item.Video.Id).ToHashSet(StringComparer.Ordinal);
        var added = 0;
        foreach (var video in _preview.Videos)
        {
            if (!existingIds.Add(video.Id)) continue;
            var item = new QueueItem { Video = video };
            _queue.Add(item);
            _sessionItems.Add(item);
            added++;
        }
        RefreshPreviewQueueButton();
        StatusText.Text = added == 0
            ? "Every video from this URL is already queued"
            : _preview.IsPlaylist ? $"Added {added} playlist video(s) in order" : $"Queued: {_preview.Title}";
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
            item.DetailText = "Removed from queue";
            item.HealthText = "Not scheduled";
        }
        RefreshPreviewQueueButton();
        UpdateQueueUi();
        SaveQueueCheckpoint();
    }

    private void ClearCompletedButton_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _queue.Where(x => x.IsFinished).ToList()) _queue.Remove(item);
        StatusText.Text = "Finished items cleared from the visible queue; they remain available in the session log.";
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
            failedItems[index].DetailText = "Prioritized for retry";
            _queue.Insert(index, failedItems[index]);
        }

        StatusText.Text = $"Moved {failedItems.Count} failed or cancelled item(s) to the front of the queue.";
        UpdateQueueUi();
        SaveQueueCheckpoint();
    }

    private void ExportLogButton_Click(object sender, RoutedEventArgs e)
    {
        if (_sessionItems.Count == 0) return;
        var timestamp = DateTimeOffset.Now;
        var dialog = new SaveFileDialog
        {
            Title = "Save VoxVault conversion progress log",
            Filter = "Text report (*.txt)|*.txt|All files (*.*)|*.*",
            DefaultExt = ".txt",
            AddExtension = true,
            FileName = $"VoxVault conversion log {timestamp:yyyy-MM-dd HHmmss}.txt",
            InitialDirectory = Directory.Exists(OutputFolderTextBox.Text)
                ? OutputFolderTextBox.Text
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var report = ConversionLog.Create(_sessionItems.ToList(), timestamp, GetQueueRunStatus());
            File.WriteAllText(dialog.FileName, report, new System.Text.UTF8Encoding(true));
            StatusText.Text = $"Progress log saved: {dialog.FileName}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"VoxVault could not save the progress log.\n\n{ex.Message}",
                "Save progress log", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isDownloading || !_tools.IsReady) return;
        var pending = _queue.Where(x => x.State == QueueItemState.Queued).ToList();
        if (pending.Count == 0) return;

        var options = ReadDownloadOptions();
        try
        {
            Directory.CreateDirectory(options.OutputFolder);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"VoxVault cannot use that output folder.\n\n{ex.Message}", "Output folder", MessageBoxButton.OK, MessageBoxImage.Warning);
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
            item.HealthText = "Active · starting now";
            _activeItem = item;
            _lastActivityUtc = DateTime.UtcNow;
            QueueSummaryText.Text = $"Working on {pending.IndexOf(item) + 1} of {pending.Count}";
            StatusText.Text = $"Downloading: {item.Title}";
            UpdateQueueDashboard();
            SaveQueueCheckpoint();

            var progress = new Progress<DownloadProgress>(value =>
            {
                item.Progress = value.Percent;
                item.DetailText = value.Detail;
                item.IsIndeterminate = value.IsIndeterminate;
                item.HealthText = "Active · updated just now";
                _lastActivityUtc = DateTime.UtcNow;
                StatusText.Text = $"{value.Stage}: {item.Title} · {value.Detail}";
                var nextState = value.Stage switch
                {
                    "Converting" => QueueItemState.Converting,
                    "Finalizing" => QueueItemState.Converting,
                    "Completed" => QueueItemState.Completed,
                    "Skipped" => QueueItemState.Skipped,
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
                item.State = result.WasSkipped ? QueueItemState.Skipped : QueueItemState.Completed;
                item.DetailText = result.WasSkipped ? "Duplicate protected" : "MP3 ready";
                item.HealthText = result.WasSkipped ? "No download needed" : "Finished successfully";
                succeeded++;
            }
            catch (OperationCanceledException)
            {
                item.State = QueueItemState.Cancelled;
                item.IsIndeterminate = false;
                item.DetailText = "Stopped safely";
                item.HealthText = "Stopped by you";
                break;
            }
            catch (Exception ex)
            {
                item.State = QueueItemState.Failed;
                item.IsIndeterminate = false;
                item.DetailText = Shorten(ex.Message, 72);
                item.HealthText = "Stopped after an error";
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
                item.DetailText = "Queue stopped";
                item.HealthText = "Not started";
            }
            StatusText.Text = "Download queue cancelled";
        }
        else
        {
            StatusText.Text = failed == 0
                ? $"Queue finished · {succeeded} item(s) handled"
                : $"Queue finished · {succeeded} handled, {failed} failed";
        }

        _isDownloading = false;
        _pauseRequested = false;
        _isPausedBetweenItems = false;
        _resumeSignal = null;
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
            PauseButton.Content = "Pause queue";
            StatusText.Text = wasPaused
                ? "Resuming the queue…"
                : "Pause request cancelled; the queue will continue.";
        }
        else
        {
            _pauseRequested = true;
            PauseButton.Content = "Resume queue";
            StatusText.Text = _activeItem is null
                ? "Pausing the queue…"
                : "Pause requested; the current item will finish safely first.";
        }

        SaveQueueCheckpoint();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        CancelButton.IsEnabled = false;
        StatusText.Text = "Stopping after the current process exits…";
        _pauseRequested = false;
        _resumeSignal?.TrySetResult(true);
        _downloadCts?.Cancel();
        SaveQueueCheckpoint();
    }

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose where VoxVault saves MP3 files",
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
            Directory.CreateDirectory(OutputFolderTextBox.Text);
            Process.Start(new ProcessStartInfo("explorer.exe", OutputFolderTextBox.Text) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Open output folder", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void EngineButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isInstalling) return;
        _isInstalling = true;
        _engineCts = new CancellationTokenSource();
        EngineButton.IsEnabled = false;
        EngineButton.Content = "Working…";
        EngineProgressBar.Visibility = Visibility.Visible;
        EngineProgressText.Visibility = Visibility.Visible;
        EngineStatusText.Text = "Installing engine…";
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
            StatusText.Text = "Media engine installed successfully";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Media engine setup cancelled";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Media engine setup failed";
            MessageBox.Show(this, $"Could not set up the media engine.\n\n{ex.Message}\n\nCheck your internet connection and try again.",
                "Engine setup", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _isInstalling = false;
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
            EngineStatusText.Text = "Engine ready";
            EngineDetailText.Text = await _tools.GetVersionSummaryAsync();
            EngineButton.Content = "Update";
        }
        else
        {
            EngineDot.Fill = (Brush)FindResource("DangerBrush");
            EngineStatusText.Text = "Setup required";
            EngineDetailText.Text = $"{_tools.MissingToolsDescription}. One-time download required.";
            EngineButton.Content = "Set up";
        }

        EngineButton.IsEnabled = !_isInstalling && !_isDownloading;
        UpdateQueueUi();
    }

    private void SetDownloadControls(bool running)
    {
        StartButton.IsEnabled = false;
        PauseButton.IsEnabled = running;
        PauseButton.Content = _pauseRequested ? "Resume queue" : "Pause queue";
        CancelButton.IsEnabled = running;
        InspectButton.IsEnabled = !running;
        if (running) AddQueueButton.IsEnabled = false;
        else RefreshPreviewQueueButton();
        ClearCompletedButton.IsEnabled = _queue.Any(x => x.IsFinished);
        ExportLogButton.IsEnabled = _sessionItems.Count > 0;
        RetryFailedButton.IsEnabled = !running && _queue.Any(item => item.State is QueueItemState.Failed or QueueItemState.Cancelled);
        EngineButton.IsEnabled = !running && !_isInstalling;
        OutputFolderTextBox.IsEnabled = !running;
        QualityComboBox.IsEnabled = !running;
        MetadataCheckBox.IsEnabled = !running;
        ThumbnailCheckBox.IsEnabled = !running;
        ChaptersCheckBox.IsEnabled = !running;
        SidecarsCheckBox.IsEnabled = !running;
    }

    private void UpdateQueueUi()
    {
        QueueCountText.Text = _queue.Count.ToString(CultureInfo.InvariantCulture);
        EmptyQueueText.Visibility = _queue.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearCompletedButton.IsEnabled = _queue.Any(x => x.IsFinished);
        ExportLogButton.IsEnabled = _sessionItems.Count > 0;
        RetryFailedButton.IsEnabled = !_isDownloading && _queue.Any(item => item.State is QueueItemState.Failed or QueueItemState.Cancelled);
        UpdateQueueDashboard();
        var pending = _queue.Count(x => x.State == QueueItemState.Queued);
        StartButton.IsEnabled = !_isDownloading && _tools.IsReady && pending > 0;
        StartButton.Content = pending > 0
            ? _restoredQueueAwaitingResume ? $"Resume saved queue ({pending})" : $"Download queue ({pending})"
            : "Download queue";
        if (!_isDownloading)
        {
            QueueSummaryText.Text = _queue.Count == 0
                ? "Ready when you are"
                : _restoredQueueAwaitingResume ? $"Recovered safely · {pending} waiting" : $"{pending} ready to download";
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
            AddQueueButton.Content = "Add to queue";
            return;
        }

        var queuedIds = _queue.Select(item => item.Video.Id).ToHashSet(StringComparer.Ordinal);
        var remaining = _preview.Videos.Count(video => !queuedIds.Contains(video.Id));
        AddQueueButton.IsEnabled = !_isDownloading && remaining > 0;
        AddQueueButton.Content = remaining == 0
            ? "Already queued"
            : _preview.IsPlaylist ? $"Queue {remaining} videos" : "Add to queue";
    }

    private void ActivityTimer_Tick(object? sender, EventArgs e)
    {
        if (_activeItem is null || _activeItem.State is not (QueueItemState.Downloading or QueueItemState.Converting)) return;
        var quietFor = DateTime.UtcNow - _lastActivityUtc;
        _activeItem.HealthText = quietFor.TotalSeconds switch
        {
            < 5 => "Active · updated just now",
            < 20 => $"Active · updated {(int)quietFor.TotalSeconds}s ago",
            < 90 => $"Still working · no new engine update for {(int)quietFor.TotalSeconds}s",
            _ => $"Possibly stalled · no engine update for {FormatQuietTime(quietFor)}"
        };
    }

    private async Task<bool> WaitForQueueResumeAsync(CancellationToken cancellationToken)
    {
        if (!_pauseRequested) return !cancellationToken.IsCancellationRequested;

        _isPausedBetweenItems = true;
        _resumeSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        QueueSummaryText.Text = "Queue paused between items";
        StatusText.Text = "Queue paused safely. Select Resume queue to continue.";
        PauseButton.Content = "Resume queue";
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
            StatusText.Text = "Recovered an interrupted or paused queue. Review it, then select Resume saved queue.";
        else if (_queue.Count > 0)
            StatusText.Text = "Restored the saved queue from the previous session.";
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
        if (_isPausedBetweenItems) return "Paused safely between items";
        if (_pauseRequested) return "Pause requested; current item is finishing";
        if (_isDownloading) return "Running";
        if (_restoredQueueAwaitingResume) return "Recovered and awaiting resume";
        return "Idle";
    }

    private DownloadOptions ReadDownloadOptions()
    {
        var quality = (QualityComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "256K";
        return new DownloadOptions(
            OutputFolderTextBox.Text,
            quality,
            MetadataCheckBox.IsChecked == true,
            ThumbnailCheckBox.IsChecked == true,
            ChaptersCheckBox.IsChecked == true,
            SidecarsCheckBox.IsChecked == true);
    }

    private void LoadSettings()
    {
        var settings = SettingsStore.Load();
        OutputFolderTextBox.Text = settings.OutputFolder;
        foreach (var item in QualityComboBox.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag?.ToString(), settings.Quality, StringComparison.OrdinalIgnoreCase))
            {
                QualityComboBox.SelectedItem = item;
                break;
            }
        }
        MetadataCheckBox.IsChecked = settings.EmbedMetadata;
        ThumbnailCheckBox.IsChecked = settings.EmbedThumbnail;
        ChaptersCheckBox.IsChecked = settings.SplitChapters;
        SidecarsCheckBox.IsChecked = settings.SaveSidecars;
    }

    private void SaveSettings()
    {
        try
        {
            var options = ReadDownloadOptions();
            SettingsStore.Save(new AppSettings
            {
                OutputFolder = options.OutputFolder,
                Quality = options.Quality,
                EmbedMetadata = options.EmbedMetadata,
                EmbedThumbnail = options.EmbedThumbnail,
                SplitChapters = options.SplitChapters,
                SaveSidecars = options.SaveSidecars
            });
        }
        catch
        {
            // Settings persistence is helpful but not critical to downloads.
        }
    }

    private void ShowUrlError(string message)
    {
        UrlErrorText.Text = message;
        UrlErrorText.Visibility = Visibility.Visible;
    }

    private void HideUrlError() => UrlErrorText.Visibility = Visibility.Collapsed;

    private static string FormatUploadDate(string? value)
    {
        return DateTime.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.ToString("MMM d, yyyy", CultureInfo.CurrentCulture)
            : string.Empty;
    }

    private static string Shorten(string value, int max) => value.Length <= max ? value : value[..(max - 1)] + "…";

    private static string FormatQuietTime(TimeSpan value) => value.TotalMinutes >= 1
        ? $"{(int)value.TotalMinutes}m {value.Seconds}s"
        : $"{value.Seconds}s";
}
