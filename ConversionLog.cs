using System.Text;

namespace VoxVaultMP3;

public static class ConversionLog
{
    public static string Create(
        IReadOnlyCollection<QueueItem> items,
        DateTimeOffset generatedAt,
        string? queueStatus = null)
    {
        var completed = items.Count(item => item.State == QueueItemState.Completed);
        var skipped = items.Count(item => item.State == QueueItemState.Skipped);
        var failed = items.Count(item => item.State == QueueItemState.Failed);
        var cancelled = items.Count(item => item.State == QueueItemState.Cancelled);
        var active = items.Count(item => item.State is QueueItemState.Downloading or QueueItemState.Converting);
        var waiting = items.Count(item => item.State == QueueItemState.Queued);
        var queueStatistics = QueueStatistics.From(items);

        var text = new StringBuilder();
        text.AppendLine(L.T("log.title"));
        text.AppendLine(new string('=', 34));
        text.AppendLine(L.T("log.generated", generatedAt.ToString("yyyy-MM-dd HH:mm:ss zzz", L.Culture)));
        text.AppendLine(L.T("log.queueStatus", queueStatus ?? L.T("run.idle")));
        text.AppendLine(L.T("log.scope"));
        text.AppendLine();
        text.AppendLine(L.T("log.summary"));
        text.AppendLine($"{L.T("log.progress")}: {queueStatistics.ProgressText}");
        text.AppendLine($"{L.T("log.total")}: {items.Count}");
        text.AppendLine($"{L.T("log.successful")}: {completed}");
        text.AppendLine($"{L.T("log.already")}: {skipped}");
        text.AppendLine($"{L.T("log.failedCount")}: {failed}");
        text.AppendLine($"{L.T("log.cancelledCount")}: {cancelled}");
        text.AppendLine($"{L.T("log.activeCount")}: {active}");
        text.AppendLine($"{L.T("log.waitingCount")}: {waiting}");
        text.AppendLine();
        text.AppendLine(L.T("log.items"));

        var number = 0;
        foreach (var item in items.OrderBy(item => item.AddedAt))
        {
            number++;
            text.AppendLine();
            text.AppendLine($"{number}. [{Category(item.State)}] {InputSafety.CleanSingleLine(item.Title, 1_000, L.T("fallback.untitled"))}");
            text.AppendLine($"   {L.T("log.status")}: {item.StatusText}");
            text.AppendLine($"   {L.T("log.url")}: {item.Video.Url}");
            text.AppendLine($"   {L.T("log.duration")}: {item.DurationText}");
            text.AppendLine($"   {L.T("log.added")}: {item.AddedAt:yyyy-MM-dd HH:mm:ss zzz}");
            if (item.FinishedAt is { } finished)
                text.AppendLine($"   {L.T("log.finished")}: {finished:yyyy-MM-dd HH:mm:ss zzz}");
            if (!string.IsNullOrWhiteSpace(item.OutputPath))
                text.AppendLine($"   {L.T("log.output")}: {InputSafety.CleanSingleLine(item.OutputPath, 32_767, string.Empty)}");
            if (item.OutputSizeBytes is not null)
                text.AppendLine($"   {L.T("log.size")}: {item.OutputSizeText}");
            if (!string.IsNullOrWhiteSpace(item.DetailText))
                text.AppendLine($"   {L.T("log.detail")}: {InputSafety.CleanSingleLine(item.DetailText, 2_000, string.Empty)}");
        }

        text.AppendLine();
        text.AppendLine(L.T("log.end"));
        return text.ToString();
    }

    private static string Category(QueueItemState state) => state switch
    {
        QueueItemState.Completed => L.T("log.success"),
        QueueItemState.Skipped => L.T("log.archived"),
        QueueItemState.Failed => L.T("log.failed"),
        QueueItemState.Cancelled => L.T("log.cancelled"),
        QueueItemState.Downloading => $"{L.T("log.processing")} - {L.T("stage.downloading")}",
        QueueItemState.Converting => $"{L.T("log.processing")} - {L.T("stage.converting")}",
        _ => L.T("log.waiting")
    };
}
