using System.IO;
using System.Text.Json;

namespace VoxVaultMP3;

public sealed class QueueCheckpoint
{
    public bool RequiresResume { get; set; }
    public List<QueueCheckpointItem> Items { get; set; } = new();
}

public sealed class QueueCheckpointItem
{
    public required VideoInfo Video { get; set; }
    public QueueItemState State { get; set; }
    public double Progress { get; set; }
    public string DetailText { get; set; } = string.Empty;
    public string HealthText { get; set; } = string.Empty;
    public string? OutputPath { get; set; }
    public long? OutputSizeBytes { get; set; }
    public DateTimeOffset AddedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public bool Visible { get; set; }
    public int? VisibleOrder { get; set; }
}

public sealed record RestoredQueueItem(QueueItem Item, bool Visible, int VisibleOrder);
public sealed record RestoredQueue(IReadOnlyList<RestoredQueueItem> Items, bool RequiresResume);

public static class QueueCheckpointStore
{
    private const long MaximumCheckpointBytes = 20 * 1024 * 1024;
    public const int MaximumItems = 5_000;
    private static readonly string DirectoryPath = SettingsStore.DataDirectory;
    private static readonly string FilePath = Path.Combine(DirectoryPath, "queue-session.json");
    private static readonly string LegacyFilePath = Path.Combine(SettingsStore.LegacyVoxVaultDirectory, "queue-session.json");

    public static QueueCheckpoint? Load() => Load(File.Exists(FilePath) ? FilePath : LegacyFilePath);

    internal static QueueCheckpoint? Load(string filePath)
    {
        try
        {
            var file = new FileInfo(filePath);
            if (!file.Exists || file.Length <= 0 || file.Length > MaximumCheckpointBytes) return null;
            var checkpoint = JsonSerializer.Deserialize<QueueCheckpoint>(File.ReadAllText(filePath));
            if (checkpoint is null) return null;
            checkpoint.Items = checkpoint.Items.Take(MaximumItems).ToList();
            return checkpoint;
        }
        catch
        {
            // A damaged checkpoint must not prevent the application from opening.
            return null;
        }
    }

    public static RestoredQueue Materialize(QueueCheckpoint checkpoint)
    {
        var restored = new List<RestoredQueueItem>();
        var interrupted = false;
        var fallbackVisibleOrder = 0;
        var now = DateTimeOffset.Now;
        foreach (var saved in checkpoint.Items.Take(MaximumItems))
        {
            var source = saved.Video;
            if (source is null || !InputSafety.IsSafeVideoId(source.Id) || string.IsNullOrWhiteSpace(source.Url) || source.Url.Length > 4_096 ||
                !YtDlpService.TryValidateYouTubeVideoUrl(source.Url, out _, out _)) continue;

            var state = Enum.IsDefined(saved.State) ? saved.State : QueueItemState.Queued;
            var detail = InputSafety.CleanSingleLine(saved.DetailText, 2_000, string.Empty);
            var health = InputSafety.CleanSingleLine(saved.HealthText, 1_000, string.Empty);
            var progress = double.IsFinite(saved.Progress) ? Math.Clamp(saved.Progress, 0, 100) : 0;
            if (state is QueueItemState.Downloading or QueueItemState.Converting)
            {
                state = QueueItemState.Queued;
                progress = 0;
                detail = L.T("detail.interrupted");
                health = L.T("health.partialReusable");
                interrupted = true;
            }

            var duration = double.IsFinite(source.DurationSeconds)
                ? Math.Clamp(source.DurationSeconds, 0, TimeSpan.FromDays(365).TotalSeconds)
                : 0;
            var video = new VideoInfo(
                source.Id,
                InputSafety.CanonicalYouTubeVideoUrl(source.Id),
                InputSafety.CleanSingleLine(source.Title, 1_000, L.T("fallback.untitled")),
                InputSafety.CleanSingleLine(source.Creator, 500, L.T("fallback.creator")),
                duration,
                InputSafety.CleanSingleLine(source.UploadDate, 32, string.Empty),
                InputSafety.SafeThumbnailUrl(source.ThumbnailUrl),
                Math.Clamp(source.ChapterCount, 0, 10_000));
            var addedAt = IsPlausibleTimestamp(saved.AddedAt, now) ? saved.AddedAt : now;
            var item = new QueueItem { Video = video, AddedAt = addedAt };
            var outputPath = saved.OutputPath is { Length: <= 32_767 } && OutputPathResolver.IsCandidatePath(video.Id, saved.OutputPath)
                ? saved.OutputPath
                : null;
            var outputSizeBytes = saved.OutputSizeBytes is >= 0 ? saved.OutputSizeBytes : null;
            if (outputPath is not null && TryGetLocalFileSize(outputPath) is { } currentSize)
                outputSizeBytes = currentSize;
            DateTimeOffset? finishedAt = saved.FinishedAt is { } finished && IsPlausibleTimestamp(finished, now) ? finished : null;
            item.Restore(state, progress, detail, health, outputPath, outputSizeBytes, finishedAt);
            var visibleOrder = saved.Visible
                ? saved.VisibleOrder.GetValueOrDefault(fallbackVisibleOrder++)
                : int.MaxValue;
            restored.Add(new RestoredQueueItem(
                item,
                saved.Visible,
                Math.Clamp(visibleOrder, 0, MaximumItems - 1)));
        }

        var hasWorkToResume = restored.Any(saved => saved.Item.State == QueueItemState.Queued);
        return new RestoredQueue(restored, (checkpoint.RequiresResume || interrupted) && hasWorkToResume);
    }

    public static void Save(
        IReadOnlyCollection<QueueItem> sessionItems,
        IReadOnlyCollection<QueueItem> visibleItems,
        bool requiresResume) => Save(sessionItems, visibleItems, requiresResume, FilePath);

    internal static void Save(
        IReadOnlyCollection<QueueItem> sessionItems,
        IReadOnlyCollection<QueueItem> visibleItems,
        bool requiresResume,
        string filePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath) ?? DirectoryPath);
        var visibleOrder = visibleItems
            .Select((item, index) => (item, index))
            .ToDictionary(entry => entry.item, entry => entry.index);
        var checkpoint = new QueueCheckpoint
        {
            RequiresResume = requiresResume,
            Items = sessionItems.Take(MaximumItems).Select(item => new QueueCheckpointItem
            {
                Video = item.Video,
                State = item.State,
                Progress = item.Progress,
                DetailText = item.DetailText,
                HealthText = item.HealthText,
                OutputPath = item.OutputPath,
                OutputSizeBytes = item.OutputSizeBytes,
                AddedAt = item.AddedAt,
                FinishedAt = item.FinishedAt,
                Visible = visibleOrder.ContainsKey(item),
                VisibleOrder = visibleOrder.TryGetValue(item, out var index) ? index : null
            }).ToList()
        };

        var bytes = JsonSerializer.SerializeToUtf8Bytes(checkpoint, new JsonSerializerOptions { WriteIndented = true });
        var temporaryPath = filePath + ".tmp";
        using (var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None,
                   16 * 1024, FileOptions.WriteThrough))
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporaryPath, filePath, overwrite: true);
    }

    private static bool IsPlausibleTimestamp(DateTimeOffset value, DateTimeOffset now) =>
        value.Year >= 2000 && value <= now.AddDays(1);

    private static long? TryGetLocalFileSize(string path)
    {
        // Do not probe restored UNC/network paths during startup. A saved size is
        // still displayed, while local files are refreshed from their current size.
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        return QueueItem.TryGetFileSize(path);
    }
}
