using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace VoxVaultMP3;

public sealed record VideoInfo(
    string Id,
    string Url,
    string Title,
    string Creator,
    double DurationSeconds,
    string? UploadDate,
    string? ThumbnailUrl,
    int ChapterCount)
{
    public string DurationText => FormatDuration(DurationSeconds);

    public static string FormatDuration(double seconds)
    {
        var value = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return value.TotalHours >= 1
            ? $"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}"
            : $"{value.Minutes}:{value.Seconds:00}";
    }
}

public sealed record InspectionResult(
    string Title,
    string Creator,
    string? ThumbnailUrl,
    IReadOnlyList<VideoInfo> Videos,
    bool IsPlaylist)
{
    public int VideoCount => Videos.Count;
    public double KnownDurationSeconds => Videos.Sum(video => video.DurationSeconds);
}

public enum QueueItemState
{
    Queued,
    Downloading,
    Converting,
    Completed,
    Skipped,
    Failed,
    Cancelled
}

public enum MediaKind
{
    Video,
    Audio
}

public enum DownloadStage
{
    Downloading,
    Converting,
    Finalizing,
    Completed,
    Skipped
}

public sealed class QueueItem : INotifyPropertyChanged
{
    private double _progress;
    private QueueItemState _state = QueueItemState.Queued;
    private string _detailText = string.Empty;
    private string _healthText = string.Empty;
    private bool _isIndeterminate;
    private string? _outputPath;
    private long? _outputSizeBytes;
    private DateTimeOffset? _finishedAt;

    public required VideoInfo Video { get; init; }
    public DateTimeOffset AddedAt { get; init; } = DateTimeOffset.Now;
    public string Title => Video.Title;
    public string DurationText => Video.DurationText;

    public double Progress
    {
        get => _progress;
        set
        {
            if (SetField(ref _progress, Math.Clamp(value, 0, 100)))
                OnPropertyChanged(nameof(ProgressLabel));
        }
    }

    public QueueItemState State
    {
        get => _state;
        set
        {
            if (SetField(ref _state, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(IsFinished));
                OnPropertyChanged(nameof(HasLaunchableOutput));
                FinishedAt = IsFinished ? DateTimeOffset.Now : null;
            }
        }
    }

    public string DetailText
    {
        get => _detailText;
        set => SetField(ref _detailText, value);
    }

    public string HealthText
    {
        get => _healthText;
        set => SetField(ref _healthText, value);
    }

    public bool IsIndeterminate
    {
        get => _isIndeterminate;
        set
        {
            if (SetField(ref _isIndeterminate, value))
                OnPropertyChanged(nameof(ProgressLabel));
        }
    }

    public string ProgressLabel => IsIndeterminate ? L.T("working") : $"{Progress:0}%";

    public string? OutputPath
    {
        get => _outputPath;
        set
        {
            if (SetField(ref _outputPath, value))
            {
                OnPropertyChanged(nameof(HasLaunchableOutput));
                OnPropertyChanged(nameof(LaunchOutputText));
                OnPropertyChanged(nameof(OpenOutputLocationText));
            }
        }
    }

    public long? OutputSizeBytes
    {
        get => _outputSizeBytes;
        set
        {
            var normalized = value is >= 0 ? value : null;
            if (SetField(ref _outputSizeBytes, normalized))
                OnPropertyChanged(nameof(OutputSizeText));
        }
    }

    public string OutputSizeText => OutputSizeBytes is { } bytes ? FormatFileSize(bytes) : string.Empty;

    public bool HasLaunchableOutput => State == QueueItemState.Completed && OutputPathResolver.IsCandidatePath(Video.Id, OutputPath);

    public string LaunchOutputText
    {
        get
        {
            var extension = Path.GetExtension(OutputPath ?? string.Empty);
            return extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".m4a", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".opus", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".wav", StringComparison.OrdinalIgnoreCase)
                ? L.T("output.launchAudio")
                : L.T("output.launchVideo");
        }
    }

    public string OpenOutputLocationText => L.T("output.openLocation");

    public DateTimeOffset? FinishedAt
    {
        get => _finishedAt;
        private set => SetField(ref _finishedAt, value);
    }

    public string StatusText => State switch
    {
        QueueItemState.Queued => L.T("state.queued"),
        QueueItemState.Downloading => L.T("state.downloading"),
        QueueItemState.Converting => L.T("state.converting"),
        QueueItemState.Completed => L.T("state.completed"),
        QueueItemState.Skipped => L.T("state.skipped"),
        QueueItemState.Failed => L.T("state.failed"),
        QueueItemState.Cancelled => L.T("state.cancelled"),
        _ => State.ToString()
    };

    public bool IsFinished => State is QueueItemState.Completed or QueueItemState.Skipped or QueueItemState.Failed or QueueItemState.Cancelled;

    public void Reset()
    {
        State = QueueItemState.Queued;
        Progress = 0;
        DetailText = string.Empty;
        HealthText = string.Empty;
        IsIndeterminate = false;
        OutputPath = null;
        OutputSizeBytes = null;
    }

    public void Restore(
        QueueItemState state,
        double progress,
        string detailText,
        string healthText,
        string? outputPath,
        long? outputSizeBytes,
        DateTimeOffset? finishedAt)
    {
        State = state;
        Progress = progress;
        DetailText = detailText;
        HealthText = healthText;
        IsIndeterminate = false;
        OutputPath = outputPath;
        OutputSizeBytes = outputSizeBytes;
        FinishedAt = finishedAt;
    }

    public void RefreshOutputSizeFromDisk()
    {
        OutputSizeBytes = TryGetFileSize(OutputPath);
    }

    public static long? TryGetFileSize(string? path)
    {
        if (!IsSupportedMediaPath(path)) return null;
        try
        {
            var file = new FileInfo(path!);
            return file.Exists ? file.Length : null;
        }
        catch
        {
            return null;
        }
    }

    public static string FormatFileSize(long bytes)
    {
        var safeBytes = Math.Max(0, bytes);
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = (double)safeBytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{safeBytes.ToString(L.Culture)} {units[unit]}"
            : $"{value.ToString("0.#", L.Culture)} {units[unit]}";
    }

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ProgressLabel));
        OnPropertyChanged(nameof(OutputSizeText));
        OnPropertyChanged(nameof(LaunchOutputText));
        OnPropertyChanged(nameof(OpenOutputLocationText));
    }

    public static bool IsSupportedMediaPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            if (!Path.IsPathFullyQualified(path)) return false;
            var fullPath = Path.GetFullPath(path);
            if (fullPath.StartsWith(@"\\?\", StringComparison.Ordinal) ||
                fullPath.StartsWith(@"\\.\", StringComparison.Ordinal)) return false;
            var searchFrom = fullPath.Length >= 2 && fullPath[1] == ':' ? 2 : 0;
            if (fullPath.IndexOf(':', searchFrom) >= 0) return false;
            return Path.GetExtension(fullPath).ToLowerInvariant() is ".mp4" or ".mkv" or ".webm" or ".mp3" or ".m4a" or ".opus" or ".wav";
        }
        catch
        {
            return false;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed record DownloadOptions(
    string OutputFolder,
    MediaKind MediaKind,
    string OutputFormat,
    string VideoQuality,
    string AudioQuality,
    bool EmbedMetadata,
    bool EmbedThumbnail,
    bool SplitChapters,
    bool SaveSidecars);

public sealed record DownloadProgress(double Percent, DownloadStage Stage, string Detail, bool IsIndeterminate = false);

public sealed record DownloadResult(bool WasSkipped, string? OutputPath);
