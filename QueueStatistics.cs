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
    public string ProgressText => $"{Done} done / {Remaining} remaining";

    public string BreakdownText
    {
        get
        {
            var parts = new List<string>
            {
                $"{Saved} saved",
                $"{Archived} archived",
                $"{Failed} failed",
                $"{Cancelled} cancelled",
                $"{Active} active",
                $"{Waiting} waiting",
                $"{Total} total"
            };
            if (RemainingAudioSeconds > 0)
                parts.Add($"{FormatRemainingAudio(RemainingAudioSeconds)} audio remaining");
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

    private static string FormatRemainingAudio(double seconds)
    {
        var value = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, TimeSpan.FromDays(3650).TotalSeconds));
        if (value.TotalDays >= 1) return $"{(int)value.TotalDays}d {value.Hours}h";
        if (value.TotalHours >= 1) return $"{(int)value.TotalHours}h {value.Minutes}m";
        return $"{Math.Max(1, value.Minutes)}m";
    }
}
