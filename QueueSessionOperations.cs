namespace VoxVaultMP3;

internal static class QueueSessionOperations
{
    public static int ResetTerminalHistory(
        ICollection<QueueItem> sessionItems,
        ICollection<QueueItem> visibleItems)
    {
        var terminalItems = sessionItems.Where(item => item.IsFinished).ToHashSet();
        foreach (var item in visibleItems.Where(terminalItems.Contains).ToList())
            visibleItems.Remove(item);
        foreach (var item in terminalItems)
            sessionItems.Remove(item);
        return terminalItems.Count;
    }
}
