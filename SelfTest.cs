using System.IO;

namespace VoxVaultMP3;

internal static class SelfTest
{
    public static int Run()
    {
        try
        {
            var accepted = new[]
            {
                "https://www.youtube.com/watch?v=abcdefghijk",
                "https://youtu.be/abcdefghijk",
                "https://www.youtube.com/shorts/abcdefghijk",
                "https://www.youtube.com/live/abcdefghijk",
                "https://www.youtube.com/playlist?list=PL1234567890",
                "https://www.youtube.com/watch?v=abcdefghijk&list=PL1234567890"
            };
            var rejected = new[]
            {
                "",
                "search words",
                "https://example.com/watch?v=abcdefghijk",
                "https://www.youtube.com/playlist",
                "https://www.youtube.com/@creator",
                "https://www.youtube.com/watch"
            };

            if (accepted.Any(url => !YtDlpService.TryValidateYouTubeVideoUrl(url, out _, out _))) return 10;
            if (rejected.Any(url => YtDlpService.TryValidateYouTubeVideoUrl(url, out _, out _))) return 11;
            if (!YtDlpService.IsPlaylistUrl(new Uri(accepted[4]))) return 14;
            if (!YtDlpService.IsPlaylistUrl(new Uri(accepted[5]))) return 15;
            if (YtDlpService.IsPlaylistUrl(new Uri(accepted[0]))) return 16;
            if (VideoInfo.FormatDuration(3723) != "1:02:03") return 12;
            if (VideoInfo.FormatDuration(125) != "2:05") return 13;
            var queueItem = new QueueItem
            {
                Video = new VideoInfo("abcdefghijk", accepted[0], "Test", "Creator", 120, null, null, 0),
                Progress = 82,
                IsIndeterminate = true
            };
            if (queueItem.ProgressLabel != "Working…") return 17;
            queueItem.IsIndeterminate = false;
            if (queueItem.ProgressLabel != "82%") return 18;
            queueItem.State = QueueItemState.Completed;
            queueItem.DetailText = "MP3 ready";
            var failedItem = new QueueItem
            {
                Video = new VideoInfo("failed12345", accepted[0], "Failed test", "Creator", 60, null, null, 0),
                State = QueueItemState.Failed,
                DetailText = "Network failure"
            };
            var activeItem = new QueueItem
            {
                Video = new VideoInfo("active12345", accepted[0], "Active test", "Creator", 90, null, null, 0),
                State = QueueItemState.Downloading
            };
            var report = ConversionLog.Create(new[] { queueItem, failedItem, activeItem }, DateTimeOffset.Now, "Paused safely between items");
            if (!report.Contains("Successful conversions: 1", StringComparison.Ordinal)) return 19;
            if (!report.Contains("Failed conversions:     1", StringComparison.Ordinal)) return 20;
            if (!report.Contains("Currently processing:   1", StringComparison.Ordinal)) return 21;
            if (!report.Contains("[SUCCESS] Test", StringComparison.Ordinal)) return 22;
            if (!report.Contains("[FAILED] Failed test", StringComparison.Ordinal)) return 23;
            if (!report.Contains("Queue status: Paused safely between items", StringComparison.Ordinal)) return 24;

            var checkpointItem = new QueueItem
            {
                Video = new VideoInfo("resume12345", accepted[0], "Resume test", "Creator", 180, null, null, 0)
            };
            checkpointItem.Restore(QueueItemState.Queued, 0, "Interrupted session · ready to resume", "Partial data reusable", null, null);
            if (checkpointItem.State != QueueItemState.Queued || checkpointItem.DetailText.Length == 0) return 25;

            var restored = QueueCheckpointStore.Materialize(new QueueCheckpoint
            {
                RequiresResume = false,
                Items = new List<QueueCheckpointItem>
                {
                    new()
                    {
                        Video = activeItem.Video,
                        State = QueueItemState.Converting,
                        Progress = 82,
                        AddedAt = DateTimeOffset.Now,
                        Visible = true
                    },
                    new()
                    {
                        Video = activeItem.Video with { Url = "https://example.com/not-allowed" },
                        State = QueueItemState.Queued,
                        AddedAt = DateTimeOffset.Now,
                        Visible = true
                    }
                }
            });
            if (!restored.RequiresResume || restored.Items.Count != 1) return 26;
            if (restored.Items[0].Item.State != QueueItemState.Queued || restored.Items[0].Item.Progress != 0) return 27;
            if (!restored.Items[0].Item.DetailText.Contains("ready to resume", StringComparison.OrdinalIgnoreCase)) return 28;

            var selfTestDirectory = Path.Combine(Path.GetTempPath(), $"VoxVault-self-test-{Guid.NewGuid():N}");
            var selfTestCheckpoint = Path.Combine(selfTestDirectory, "queue-session.json");
            try
            {
                QueueCheckpointStore.Save(new[] { activeItem }, new[] { activeItem }, true, selfTestCheckpoint);
                var loaded = QueueCheckpointStore.Load(selfTestCheckpoint);
                if (loaded is null || !loaded.RequiresResume || loaded.Items.Count != 1) return 29;
                var loadedQueue = QueueCheckpointStore.Materialize(loaded);
                if (!loadedQueue.RequiresResume || loadedQueue.Items[0].Item.State != QueueItemState.Queued) return 30;
            }
            finally
            {
                if (File.Exists(selfTestCheckpoint)) File.Delete(selfTestCheckpoint);
                var temporaryCheckpoint = selfTestCheckpoint + ".tmp";
                if (File.Exists(temporaryCheckpoint)) File.Delete(temporaryCheckpoint);
                if (Directory.Exists(selfTestDirectory)) Directory.Delete(selfTestDirectory);
            }
            return 0;
        }
        catch
        {
            return 99;
        }
    }
}
