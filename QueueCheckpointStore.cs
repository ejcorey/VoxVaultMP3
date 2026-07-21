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
    private const int MaximumRestoredItems = 5_000;
    private static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxVaultMP3");
    private static readonly string FilePath = Path.Combine(DirectoryPath, "queue-session.json");

    public static QueueCheckpoint? Load() => Load(FilePath);

    internal static QueueCheckpoint? Load(string filePath)
    {
        try
        {
            var file = new FileInfo(filePath);
            if (!file.Exists || file.Length <= 0 || file.Length > MaximumCheckpointBytes) return null;
            var checkpoint = JsonSerializer.Deserialize<QueueCheckpoint>(File.ReadAllText(filePath));
            if (checkpoint is null) return null;
            checkpoint.Items = checkpoint.Items.Take(MaximumRestoredItems).ToList();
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
        foreach (var saved in checkpoint.Items.Take(MaximumRestoredItems))
        {
            var source = saved.Video;
            if (source is null || !YtDlpService.TryValidateYouTubeVideoUrl(source.Url, out _, out _)) continue;

            var state = Enum.IsDefined(saved.State) ? saved.State : QueueItemState.Queued;
            var detail = saved.DetailText ?? string.Empty;
            var health = saved.HealthText ?? string.Empty;
            var progress = double.IsFinite(saved.Progress) ? Math.Clamp(saved.Progress, 0, 100) : 0;
            if (state is QueueItemState.Downloading or QueueItemState.Converting)
            {
                state = QueueItemState.Queued;
                progress = 0;
                detail = "Interrupted session · ready to resume";
                health = "Partial download data will be reused when available";
                interrupted = true;
            }

            var duration = double.IsFinite(source.DurationSeconds)
                ? Math.Clamp(source.DurationSeconds, 0, TimeSpan.FromDays(365).TotalSeconds)
                : 0;
            var video = new VideoInfo(
                Limit(source.Id, 200, "unknown"),
                source.Url,
                Limit(source.Title, 1_000, "Untitled video"),
                Limit(source.Creator, 500, "Unknown creator"),
                duration,
                LimitNullable(source.UploadDate, 32),
                Uri.TryCreate(source.ThumbnailUrl, UriKind.Absolute, out _) ? source.ThumbnailUrl : null,
                Math.Clamp(source.ChapterCount, 0, 10_000));
            var addedAt = saved.AddedAt.Year >= 2000 ? saved.AddedAt : DateTimeOffset.Now;
            var item = new QueueItem { Video = video, AddedAt = addedAt };
            item.Restore(state, progress, detail, health, saved.OutputPath, saved.FinishedAt);
            var visibleOrder = saved.Visible
                ? saved.VisibleOrder.GetValueOrDefault(fallbackVisibleOrder++)
                : int.MaxValue;
            restored.Add(new RestoredQueueItem(
                item,
                saved.Visible,
                Math.Clamp(visibleOrder, 0, MaximumRestoredItems - 1)));
        }

        return new RestoredQueue(restored, checkpoint.RequiresResume || interrupted);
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
            Items = sessionItems.Select(item => new QueueCheckpointItem
            {
                Video = item.Video,
                State = item.State,
                Progress = item.Progress,
                DetailText = item.DetailText,
                HealthText = item.HealthText,
                OutputPath = item.OutputPath,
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

    private static string Limit(string? value, int maximumLength, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        return value.Length <= maximumLength ? value : value[..maximumLength];
    }

    private static string? LimitNullable(string? value, int maximumLength) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Length <= maximumLength ? value : value[..maximumLength];
}
