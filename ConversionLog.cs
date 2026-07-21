using System.Text;

namespace VoxVaultMP3;

public static class ConversionLog
{
    public static string Create(
        IReadOnlyCollection<QueueItem> items,
        DateTimeOffset generatedAt,
        string queueStatus = "Idle")
    {
        var completed = items.Count(item => item.State == QueueItemState.Completed);
        var skipped = items.Count(item => item.State == QueueItemState.Skipped);
        var failed = items.Count(item => item.State == QueueItemState.Failed);
        var cancelled = items.Count(item => item.State == QueueItemState.Cancelled);
        var active = items.Count(item => item.State is QueueItemState.Downloading or QueueItemState.Converting);
        var waiting = items.Count(item => item.State == QueueItemState.Queued);
        var queueStatistics = QueueStatistics.From(items);

        var text = new StringBuilder();
        text.AppendLine("VOXVAULT MP3 CONVERSION REPORT");
        text.AppendLine(new string('=', 34));
        text.AppendLine($"Generated: {generatedAt:yyyy-MM-dd HH:mm:ss zzz}");
        text.AppendLine($"Queue status: {queueStatus}");
        text.AppendLine("Scope: current application session, including items cleared from the visible queue");
        text.AppendLine();
        text.AppendLine("SUMMARY");
        text.AppendLine($"Queue progress:         {queueStatistics.ProgressText}");
        text.AppendLine($"Total tracked:          {items.Count}");
        text.AppendLine($"Successful conversions: {completed}");
        text.AppendLine($"Already archived:       {skipped}");
        text.AppendLine($"Failed conversions:     {failed}");
        text.AppendLine($"Cancelled:              {cancelled}");
        text.AppendLine($"Currently processing:   {active}");
        text.AppendLine($"Waiting in queue:       {waiting}");
        text.AppendLine();
        text.AppendLine("ITEMS");

        var number = 0;
        foreach (var item in items.OrderBy(item => item.AddedAt))
        {
            number++;
            text.AppendLine();
            text.AppendLine($"{number}. [{Category(item.State)}] {item.Title}");
            text.AppendLine($"   Status:   {item.StatusText}");
            text.AppendLine($"   URL:      {item.Video.Url}");
            text.AppendLine($"   Duration: {item.DurationText}");
            text.AppendLine($"   Added:    {item.AddedAt:yyyy-MM-dd HH:mm:ss zzz}");
            if (item.FinishedAt is { } finished)
                text.AppendLine($"   Finished: {finished:yyyy-MM-dd HH:mm:ss zzz}");
            if (!string.IsNullOrWhiteSpace(item.OutputPath))
                text.AppendLine($"   Output:   {item.OutputPath}");
            if (!string.IsNullOrWhiteSpace(item.DetailText))
                text.AppendLine($"   Detail:   {item.DetailText}");
        }

        text.AppendLine();
        text.AppendLine("END OF REPORT");
        return text.ToString();
    }

    private static string Category(QueueItemState state) => state switch
    {
        QueueItemState.Completed => "SUCCESS",
        QueueItemState.Skipped => "ALREADY ARCHIVED",
        QueueItemState.Failed => "FAILED",
        QueueItemState.Cancelled => "CANCELLED",
        QueueItemState.Downloading => "IN PROGRESS - DOWNLOADING",
        QueueItemState.Converting => "IN PROGRESS - CONVERTING",
        _ => "WAITING"
    };
}
