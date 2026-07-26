using System.IO;
using System.IO.Compression;

namespace VoxVaultMP3;

internal static class SelfTest
{
    public static int Run()
    {
        try
        {
            L.SetLanguage(AppLanguage.English);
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
                "", "search words", "https://example.com/watch?v=abcdefghijk",
                "https://www.youtube.com/playlist", "https://www.youtube.com/@creator",
                "https://www.youtube.com/watch", "https://www.youtube.com/watch?v=",
                "https://www.youtube.com/playlist?list=", "https://www.youtube.com/watch?v=%20",
                "https://www.youtube.com/watch?v=++++", "https://www.youtube.com/playlist?list=%2Fescape"
            };

            if (accepted.Any(url => !YtDlpService.TryValidateYouTubeVideoUrl(url, out _, out _))) return 10;
            if (rejected.Any(url => YtDlpService.TryValidateYouTubeVideoUrl(url, out _, out _))) return 11;
            if (!YtDlpService.TryValidateYouTubeVideoUrl("http://youtube.com/watch?v=abcdefghijk", out var upgraded, out _) || upgraded?.Scheme != "https") return 59;
            if (YtDlpService.TryValidateYouTubeVideoUrl("https://user@youtube.com/watch?v=abcdefghijk", out _, out _) ||
                YtDlpService.TryValidateYouTubeVideoUrl("https://youtube.com:444/watch?v=abcdefghijk", out _, out _)) return 60;
            if (!YtDlpService.IsPlaylistUrl(new Uri(accepted[4])) || !YtDlpService.IsPlaylistUrl(new Uri(accepted[5]))) return 12;
            if (YtDlpService.IsPlaylistUrl(new Uri(accepted[0]))) return 13;
            if (YtDlpService.IsPlaylistUrl(new Uri("https://www.youtube.com/watch?v=abcdefghijk&list="))) return 75;
            if (!MainWindow.CanStartMediaOperation(false, false, false) ||
                MainWindow.CanStartMediaOperation(true, false, false) ||
                MainWindow.CanStartMediaOperation(false, true, false) ||
                MainWindow.CanStartMediaOperation(false, false, true)) return 76;
            if (!MainWindow.ShouldResumeAfterShutdown(true, false, false, false) ||
                MainWindow.ShouldResumeAfterShutdown(true, true, false, false) ||
                !MainWindow.ShouldResumeAfterShutdown(false, false, true, false) ||
                !MainWindow.ShouldResumeAfterShutdown(false, false, false, true)) return 78;
            if (!InputSafety.IsSafeVideoId("abc_DEF-123") || InputSafety.IsSafeVideoId("../escape") || InputSafety.IsSafeVideoId(new string('a', 129))) return 61;
            if (InputSafety.CleanSingleLine("Title\r\n[FAILED] forged", 100, "fallback") != "Title [FAILED] forged") return 62;
            if (InputSafety.SafeThumbnailUrl("file:///C:/secret.png") is not null ||
                InputSafety.SafeThumbnailUrl("https://ytimg.com.evil.example/image.jpg") is not null ||
                InputSafety.SafeThumbnailUrl("https://i.ytimg.com/vi/id/default.jpg") is null) return 63;
            if (VideoInfo.FormatDuration(3723) != "1:02:03" || VideoInfo.FormatDuration(125) != "2:05") return 14;

            var completed = new QueueItem
            {
                Video = new VideoInfo("abcdefghijk", accepted[0], "Test", "Creator", 120, null, null, 0),
                Progress = 82,
                IsIndeterminate = true
            };
            if (completed.ProgressLabel != "Working…") return 15;
            completed.IsIndeterminate = false;
            if (completed.ProgressLabel != "82%") return 16;
            completed.State = QueueItemState.Completed;
            completed.DetailText = "MP4 ready";
            completed.OutputPath = @"C:\safe\video [abcdefghijk].mp4";
            if (!completed.HasLaunchableOutput || completed.LaunchOutputText != "Launch video") return 45;
            completed.OutputPath = @"C:\safe\audio [abcdefghijk].mp3";
            if (!completed.HasLaunchableOutput || completed.LaunchOutputText != "Launch audio") return 46;
            completed.OutputPath = @"C:\safe\not-media.exe";
            if (completed.HasLaunchableOutput) return 47;
            completed.OutputPath = "relative-video.mp4";
            if (completed.HasLaunchableOutput) return 53;
            if (QueueItem.IsSupportedMediaPath(@"\\?\C:\safe\video [abcdefghijk].mp4") ||
                QueueItem.IsSupportedMediaPath(@"C:\safe\video.exe:stream.mp4")) return 71;
            completed.OutputPath = @"C:\safe\video [abcdefghijk].mp4";
            completed.OutputSizeBytes = 1_572_864;
            if (completed.OutputSizeText != "1.5 MB" || QueueItem.FormatFileSize(0) != "0 B") return 72;
            var failed = new QueueItem
            {
                Video = new VideoInfo("failed12345", accepted[0], "Failed test", "Creator", 60, null, null, 0),
                State = QueueItemState.Failed,
                DetailText = "Network failure"
            };
            var active = new QueueItem
            {
                Video = new VideoInfo("active12345", accepted[0], "Active test", "Creator", 90, null, null, 0),
                State = QueueItemState.Downloading
            };
            var statistics = QueueStatistics.From(new[] { completed, failed, active });
            if (statistics.Total != 3 || statistics.Done != 2 || statistics.Remaining != 1) return 17;
            if (statistics.ProgressText != "2 done / 1 remaining") return 18;
            var report = ConversionLog.Create(new[] { completed, failed, active }, DateTimeOffset.Now, "Paused safely between items");
            if (!report.Contains("Successful conversions: 1", StringComparison.Ordinal) ||
                !report.Contains("Failed conversions: 1", StringComparison.Ordinal) ||
                !report.Contains("[SUCCESS] Test", StringComparison.Ordinal) ||
                !report.Contains("[FAILED] Failed test", StringComparison.Ordinal) ||
                !report.Contains("Queue progress: 2 done / 1 remaining", StringComparison.Ordinal) ||
                !report.Contains("File size: 1.5 MB", StringComparison.Ordinal)) return 19;

            var resetSession = new List<QueueItem> { completed, failed, active };
            var resetVisible = new List<QueueItem> { completed, failed, active };
            if (QueueSessionOperations.ResetTerminalHistory(resetSession, resetVisible) != 2) return 57;
            if (resetSession.Count != 1 || resetVisible.Count != 1 || !ReferenceEquals(resetSession[0], active)) return 58;

            var largeQueue = Enumerable.Range(0, 172).Select(index => new QueueItem
            {
                Video = new VideoInfo($"bulk{index:0000000}", accepted[0], $"Bulk {index}", "Creator", 60, null, null, 0),
                State = index < 10 ? QueueItemState.Failed : index < 140 ? QueueItemState.Completed : QueueItemState.Queued
            }).ToList();
            if (QueueStatistics.From(largeQueue).ProgressText != "140 done / 32 remaining") return 20;
            L.SetLanguage(AppLanguage.Korean);
            if (QueueStatistics.From(largeQueue).ProgressText != "140개 완료 / 32개 남음") return 21;
            if (!ConversionLog.Create(new[] { completed, failed }, DateTimeOffset.Now).Contains("성공한 변환: 1", StringComparison.Ordinal)) return 22;

            L.SetLanguage(AppLanguage.English);
            if (!CheckFormat(MediaKind.Video, "mp4", "1080", "256K", "--merge-output-format", "mp4", "--recode-video")) return 30;
            if (!CheckFormat(MediaKind.Video, "mkv", "best", "256K", "--merge-output-format", "mkv", "--remux-video")) return 31;
            if (!CheckFormat(MediaKind.Video, "webm", "720", "256K", "--merge-output-format", "webm", "--prefer-free-formats")) return 32;
            if (!CheckFormat(MediaKind.Audio, "mp3", "1080", "320K", "--extract-audio", "--audio-format", "mp3", "--audio-quality", "320K")) return 33;
            if (!CheckFormat(MediaKind.Audio, "m4a", "1080", "256K", "--audio-format", "m4a")) return 34;
            if (!CheckFormat(MediaKind.Audio, "opus", "1080", "192K", "--audio-format", "opus")) return 35;
            var wavArgs = FormatArguments(MediaKind.Audio, "wav", "1080", "256K");
            if (!ContainsSequence(wavArgs, "--audio-format", "wav") || wavArgs.Contains("--audio-quality")) return 36;
            var tampered = new DownloadOptions("C:\\safe", MediaKind.Video, "exe", "9999", "1K", true, true, false, true);
            if (YtDlpService.NormalizeFormat(tampered) != "mp4") return 37;

            var restored = QueueCheckpointStore.Materialize(new QueueCheckpoint
            {
                Items = new List<QueueCheckpointItem>
                {
                    new() { Video = active.Video, State = QueueItemState.Converting, Progress = 82, AddedAt = DateTimeOffset.Now, Visible = true },
                    new() { Video = active.Video with { Url = "https://example.com/not-allowed" }, State = QueueItemState.Queued, AddedAt = DateTimeOffset.Now, Visible = true }
                }
            });
            if (!restored.RequiresResume || restored.Items.Count != 1 || restored.Items[0].Item.State != QueueItemState.Queued) return 40;
            if (!restored.Items[0].Item.DetailText.Contains("ready to resume", StringComparison.OrdinalIgnoreCase)) return 41;
            var terminalRestore = QueueCheckpointStore.Materialize(new QueueCheckpoint
            {
                RequiresResume = true,
                Items = new List<QueueCheckpointItem>
                {
                    new() { Video = completed.Video, State = QueueItemState.Completed, Progress = 100, AddedAt = DateTimeOffset.Now, Visible = true }
                }
            });
            if (terminalRestore.RequiresResume || terminalRestore.Items.Count != 1) return 77;

            var directory = Path.Combine(Path.GetTempPath(), $"VoxVault-self-test-{Guid.NewGuid():N}");
            var checkpointPath = Path.Combine(directory, "queue-session.json");
            var unicodeVideoPath = Path.Combine(directory, "＂은현장？ 이름이 중국인＂..끔찍했던 '가세연 체험기' [n01TiROboGo].mp4");
            var unicodeAudioPath = Path.Combine(directory, "한국어 장편 음원： 황제의 이야기 [audio123456].mp3");
            var safeZipPath = Path.Combine(directory, "safe.zip");
            var maliciousZipPath = Path.Combine(directory, "malicious.zip");
            try
            {
                QueueCheckpointStore.Save(new[] { completed, active }, new[] { active, completed }, true, checkpointPath);
                var loaded = QueueCheckpointStore.Load(checkpointPath);
                if (loaded is null || !loaded.RequiresResume || loaded.Items.Count != 2) return 42;
                var ordered = QueueCheckpointStore.Materialize(loaded).Items.Where(item => item.Visible).OrderBy(item => item.VisibleOrder).ToList();
                if (ordered.Count != 2 || ordered[0].Item.Title != "Active test" || ordered[0].Item.State != QueueItemState.Queued) return 43;
                if (ordered[1].Item.OutputSizeBytes != 1_572_864 || ordered[1].Item.OutputSizeText != "1.5 MB") return 73;

                File.WriteAllBytes(unicodeVideoPath, new byte[] { 0, 1, 2, 3 });
                File.WriteAllBytes(unicodeAudioPath, new byte[] { 4, 5, 6, 7 });
                if (QueueItem.TryGetFileSize(unicodeVideoPath) != 4) return 74;
                var corruptedVideoPath = Path.Combine(directory, "  .. ' ' [.zipMBC] [n01TiROboGo].mp4");
                var corruptedAudioPath = Path.Combine(directory, "   [audio123456].mp3");
                var resolvedVideo = OutputPathResolver.Resolve(directory, "n01TiROboGo", "mp4", corruptedVideoPath);
                var resolvedAudio = OutputPathResolver.Resolve(directory, "audio123456", "mp3", corruptedAudioPath);
                if (!string.Equals(resolvedVideo, unicodeVideoPath, StringComparison.Ordinal) || !File.Exists(resolvedVideo)) return 54;
                if (!string.Equals(resolvedAudio, unicodeAudioPath, StringComparison.Ordinal) || !File.Exists(resolvedAudio)) return 55;
                if (OutputPathResolver.Resolve(directory, "different-id", "mp4", corruptedVideoPath) is not null) return 56;
                var wrongExistingPath = Path.Combine(directory, "unrelated [other-video].mp4");
                File.WriteAllBytes(wrongExistingPath, new byte[] { 8, 9 });
                if (OutputPathResolver.Resolve(directory, "missing-video", "mp4", wrongExistingPath) is not null) return 64;

                using (var archive = ZipFile.Open(safeZipPath, ZipArchiveMode.Create))
                {
                    using var writer = new StreamWriter(archive.CreateEntry("bin/tool.exe").Open());
                    writer.Write("safe");
                }
                var safeExtract = Path.Combine(directory, "safe-extract");
                ToolManager.ExtractVerifiedArchive(safeZipPath, safeExtract);
                if (!File.Exists(Path.Combine(safeExtract, "bin", "tool.exe"))) return 65;

                using (var archive = ZipFile.Open(maliciousZipPath, ZipArchiveMode.Create))
                {
                    using var writer = new StreamWriter(archive.CreateEntry("../escape.exe").Open());
                    writer.Write("unsafe");
                }
                try
                {
                    ToolManager.ExtractVerifiedArchive(maliciousZipPath, Path.Combine(directory, "bad-extract"));
                    return 66;
                }
                catch (InvalidDataException)
                {
                    if (File.Exists(Path.Combine(directory, "escape.exe"))) return 67;
                }
                if (!ToolManager.IsAllowedDownloadUri(new Uri("https://github.com/org/repo/releases/download/v1/file.zip"), false) ||
                    !ToolManager.IsAllowedDownloadUri(new Uri("https://release-assets.githubusercontent.com/file"), true) ||
                    ToolManager.IsAllowedDownloadUri(new Uri("https://github.com.evil.example/file"), true)) return 68;
            }
            finally
            {
                if (File.Exists(checkpointPath)) File.Delete(checkpointPath);
                if (File.Exists(checkpointPath + ".tmp")) File.Delete(checkpointPath + ".tmp");
                if (File.Exists(unicodeVideoPath)) File.Delete(unicodeVideoPath);
                if (File.Exists(unicodeAudioPath)) File.Delete(unicodeAudioPath);
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }

            // Instantiate the compiled WPF view without showing it. This catches broken
            // XAML names, event handlers, resources, and startup localization wiring.
            var window = new MainWindow();
            if (string.IsNullOrWhiteSpace(window.Title)) return 44;
            if (window.AboutAuthorValueText.Text != "U Bin Kim / 김유빈") return 50;
            if (window.AboutVersionValueText.Text != "2.2.2") return 51;
            if (string.IsNullOrWhiteSpace(window.AboutFirstOpenedValueText.Text)) return 52;
            window.Measure(new System.Windows.Size(1240, 780));
            window.Arrange(new System.Windows.Rect(0, 0, 1240, 780));
            window.UpdateLayout();
            if (window.SettingsScrollViewer.ExtentHeight > window.SettingsScrollViewer.ViewportHeight + 1) return 48;
            window.Measure(new System.Windows.Size(1040, 680));
            window.Arrange(new System.Windows.Rect(0, 0, 1040, 680));
            window.UpdateLayout();
            if (window.SettingsScrollViewer.ExtentHeight > window.SettingsScrollViewer.ViewportHeight + 1) return 49;
            window.ResetSessionButton.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            if (window.ResetSessionButton.DesiredSize.Width <= 0 || window.ResetSessionButton.DesiredSize.Height <= 0) return 69;
            if (!Equals(window.ResetSessionButton.Content, L.T("queue.resetTotals"))) return 72;
            if (window.ResetSessionButton.Parent is not System.Windows.Controls.Grid resetGrid ||
                resetGrid.ColumnDefinitions.Count != 3 || System.Windows.Controls.Grid.GetColumn(window.ResetSessionButton) != 2) return 70;

            return 0;
        }
        catch
        {
            return 99;
        }
    }

    private static bool CheckFormat(MediaKind kind, string format, string videoQuality, string audioQuality, params string[] expected)
    {
        var args = FormatArguments(kind, format, videoQuality, audioQuality);
        return expected.All(args.Contains);
    }

    private static List<string> FormatArguments(MediaKind kind, string format, string videoQuality, string audioQuality)
    {
        var args = new List<string>();
        YtDlpService.AddFormatArguments(args, new DownloadOptions("C:\\safe", kind, format, videoQuality, audioQuality, true, true, false, true));
        return args;
    }

    private static bool ContainsSequence(IReadOnlyList<string> values, string first, string second)
    {
        for (var index = 0; index < values.Count - 1; index++)
            if (values[index] == first && values[index + 1] == second) return true;
        return false;
    }
}
