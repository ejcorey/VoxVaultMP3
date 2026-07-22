namespace VoxVaultMP3;

public sealed record QueueStatistics(
    int Total,
    int Saved,
    int Archived,
    int Failed,
    int Cancelled,
    int Active,
    int Waiting,
    double RemainingAudioSeconds)
{
    public int Done => Math.Max(0, Total - Remaining);
    public int Remaining => Active + Waiting;
    public int NeedsAttention => Failed + Cancelled;
    public double CompletionPercent => Total == 0 ? 0 : Done * 100d / Total;
    public string ProgressText => L.T("queue.progress", Done, Remaining);

    public string BreakdownText
    {
        get
        {
            var parts = new List<string>
            {
                L.T("queue.saved", Saved),
                L.T("queue.archived", Archived),
                L.T("queue.failed", Failed),
                L.T("queue.cancelled", Cancelled),
                L.T("queue.active", Active),
                L.T("queue.waiting", Waiting),
                L.T("queue.total", Total)
            };
            if (RemainingAudioSeconds > 0)
                parts.Add(L.T("queue.mediaRemaining", FormatRemainingMedia(RemainingAudioSeconds)));
            return string.Join(" · ", parts);
        }
    }

    public static QueueStatistics From(IEnumerable<QueueItem> items)
    {
        var list = items.ToList();
        return new QueueStatistics(
            list.Count,
            list.Count(item => item.State == QueueItemState.Completed),
            list.Count(item => item.State == QueueItemState.Skipped),
            list.Count(item => item.State == QueueItemState.Failed),
            list.Count(item => item.State == QueueItemState.Cancelled),
            list.Count(item => item.State is QueueItemState.Downloading or QueueItemState.Converting),
            list.Count(item => item.State == QueueItemState.Queued),
            list.Where(item => item.State is QueueItemState.Queued or QueueItemState.Downloading or QueueItemState.Converting)
                .Sum(item => double.IsFinite(item.Video.DurationSeconds)
                    ? Math.Max(0, item.Video.DurationSeconds)
                    : 0));
    }

    private static string FormatRemainingMedia(double seconds)
    {
        var value = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, TimeSpan.FromDays(3650).TotalSeconds));
        if (value.TotalDays >= 1) return L.T("time.dayHour", (int)value.TotalDays, value.Hours);
        if (value.TotalHours >= 1) return L.T("time.hourMinute", (int)value.TotalHours, value.Minutes);
        return L.T("time.minute", Math.Max(1, value.Minutes));
    }
}
