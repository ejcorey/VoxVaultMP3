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

public sealed class QueueItem : INotifyPropertyChanged
{
    private double _progress;
    private QueueItemState _state = QueueItemState.Queued;
    private string _detailText = string.Empty;
    private string _healthText = string.Empty;
    private bool _isIndeterminate;
    private string? _outputPath;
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

    public string ProgressLabel => IsIndeterminate ? "Working…" : $"{Progress:0}%";

    public string? OutputPath
    {
        get => _outputPath;
        set => SetField(ref _outputPath, value);
    }

    public DateTimeOffset? FinishedAt
    {
        get => _finishedAt;
        private set => SetField(ref _finishedAt, value);
    }

    public string StatusText => State switch
    {
        QueueItemState.Queued => "Queued",
        QueueItemState.Downloading => "Downloading",
        QueueItemState.Converting => "Converting to MP3",
        QueueItemState.Completed => "Saved",
        QueueItemState.Skipped => "Already archived",
        QueueItemState.Failed => "Failed",
        QueueItemState.Cancelled => "Cancelled",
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
    }

    public void Restore(
        QueueItemState state,
        double progress,
        string detailText,
        string healthText,
        string? outputPath,
        DateTimeOffset? finishedAt)
    {
        State = state;
        Progress = progress;
        DetailText = detailText;
        HealthText = healthText;
        IsIndeterminate = false;
        OutputPath = outputPath;
        FinishedAt = finishedAt;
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
    string Quality,
    bool EmbedMetadata,
    bool EmbedThumbnail,
    bool SplitChapters,
    bool SaveSidecars);

public sealed record DownloadProgress(double Percent, string Stage, string Detail, bool IsIndeterminate = false);

public sealed record DownloadResult(bool WasSkipped, string? OutputPath);
