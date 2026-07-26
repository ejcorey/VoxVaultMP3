using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VoxVaultMP3;

public sealed class YtDlpService
{
    private const int MaximumInspectionOutputCharacters = 32 * 1024 * 1024;
    private const int MaximumInspectionErrorCharacters = 2 * 1024 * 1024;
    private const int MaximumRememberedErrorCharacters = 16 * 1024;
    private static readonly Regex AnsiRegex = new("\\x1B(?:[@-Z\\\\-_]|\\[[0-?]*[ -/]*[@-~])", RegexOptions.Compiled);
    private readonly ToolManager _tools;

    public YtDlpService(ToolManager tools) => _tools = tools;

    public static bool TryValidateYouTubeVideoUrl(string input, out Uri? uri, out string error)
    {
        uri = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
        {
            error = L.T("error.url.empty");
            return false;
        }

        if (input.Length > 4_096 || !Uri.TryCreate(input.Trim(), UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp))
        {
            error = L.T("error.url.invalid");
            return false;
        }

        var host = parsed.Host.ToLowerInvariant();
        var isYouTube = host is "youtu.be" or "www.youtu.be" or "youtube.com" or "www.youtube.com" or "m.youtube.com" or "music.youtube.com";
        if (!isYouTube)
        {
            error = L.T("error.url.youtubeOnly");
            return false;
        }

        if (!parsed.IsDefaultPort || !string.IsNullOrEmpty(parsed.UserInfo))
        {
            error = L.T("error.url.invalid");
            return false;
        }

        var path = parsed.AbsolutePath.Trim('/').ToLowerInvariant();
        if (path.StartsWith("channel/", StringComparison.Ordinal) ||
            path.StartsWith('@') ||
            path.StartsWith("user/", StringComparison.Ordinal))
        {
            error = L.T("error.url.channel");
            return false;
        }

        if (host.EndsWith("youtube.com", StringComparison.Ordinal) &&
            !(path is "watch" or "playlist" ||
              path.StartsWith("shorts/", StringComparison.Ordinal) ||
              path.StartsWith("live/", StringComparison.Ordinal) ||
              path.StartsWith("embed/", StringComparison.Ordinal)))
        {
            error = L.T("error.url.direct");
            return false;
        }

        if (host.EndsWith("youtube.com", StringComparison.Ordinal) && path == "watch" &&
            !HasNonEmptyQueryParameter(parsed, "v") && !HasNonEmptyQueryParameter(parsed, "list"))
        {
            error = L.T("error.url.missingId");
            return false;
        }

        if (host.EndsWith("youtube.com", StringComparison.Ordinal) && path == "playlist" &&
            !HasNonEmptyQueryParameter(parsed, "list"))
        {
            error = L.T("error.url.missingId");
            return false;
        }

        if (host.EndsWith("youtu.be", StringComparison.Ordinal) && string.IsNullOrWhiteSpace(path))
        {
            error = L.T("error.url.missingId");
            return false;
        }

        uri = parsed.Scheme == Uri.UriSchemeHttp
            ? new UriBuilder(parsed) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri
            : parsed;
        return true;
    }

    public static bool IsPlaylistUrl(Uri uri) =>
        uri.AbsolutePath.Trim('/').Equals("playlist", StringComparison.OrdinalIgnoreCase) ||
        HasNonEmptyQueryParameter(uri, "list");

    public async Task<InspectionResult> InspectAsync(string url, CancellationToken cancellationToken)
    {
        EnsureReady();
        if (!TryValidateYouTubeVideoUrl(url, out var validatedUri, out var validationError))
            throw new InvalidOperationException(validationError);
        var uri = validatedUri!;
        var playlistRequested = IsPlaylistUrl(uri);
        var args = BaseArguments();
        args.Add("--dump-single-json");
        args.Add("--skip-download");
        args.Add("--no-warnings");
        if (playlistRequested)
        {
            args.Add("--yes-playlist");
            args.Add("--flat-playlist");
        }
        else
        {
            args.Add("--no-playlist");
        }
        args.Add(uri.AbsoluteUri);

        var result = await RunCaptureAsync(args, cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(FriendlyError(result.Error));
        }

        try
        {
            using var document = JsonDocument.Parse(result.Output);
            var root = document.RootElement;
            var type = GetString(root, "_type");
            if (playlistRequested || type is "playlist" or "multi_video")
            {
                if (!root.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
                    throw new InvalidOperationException(L.T("error.playlistEmpty"));
                if (entries.GetArrayLength() > 1000)
                    throw new InvalidOperationException(L.T("error.playlistLarge"));

                var playlistTitle = InputSafety.CleanSingleLine(GetString(root, "title"), 1_000, L.T("fallback.playlist"));
                var playlistCreator = InputSafety.CleanSingleLine(GetString(root, "channel") ?? GetString(root, "uploader"), 500, L.T("fallback.playlist"));
                var videos = new List<VideoInfo>();
                var seenIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in entries.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Object) continue;
                    var entryId = GetString(entry, "id");
                    if (!InputSafety.IsSafeVideoId(entryId) || !seenIds.Add(entryId!)) continue;
                    var entryTitle = InputSafety.CleanSingleLine(GetString(entry, "title"), 1_000, L.T("fallback.video", videos.Count + 1));
                    var availability = GetString(entry, "availability");
                    if (entryTitle is "[Private video]" or "[Deleted video]" || availability is "private" or "needs_auth") continue;
                    var entryCreator = InputSafety.CleanSingleLine(GetString(entry, "channel") ?? GetString(entry, "uploader"), 500, playlistCreator);
                    var entryDuration = NormalizeDuration(GetDouble(entry, "duration"));
                    var entryThumbnail = InputSafety.SafeThumbnailUrl(GetString(entry, "thumbnail"));
                    var entryUrl = InputSafety.CanonicalYouTubeVideoUrl(entryId!);
                    videos.Add(new VideoInfo(entryId!, entryUrl, entryTitle, entryCreator, entryDuration,
                        InputSafety.CleanSingleLine(GetString(entry, "upload_date"), 32, string.Empty), entryThumbnail, 0));
                }

                if (videos.Count == 0)
                    throw new InvalidOperationException(L.T("error.playlistEmpty"));

                var playlistThumbnail = InputSafety.SafeThumbnailUrl(GetString(root, "thumbnail")) ?? videos.FirstOrDefault(video => !string.IsNullOrWhiteSpace(video.ThumbnailUrl))?.ThumbnailUrl;
                return new InspectionResult(playlistTitle, playlistCreator, playlistThumbnail, videos, true);
            }

            if (root.TryGetProperty("is_live", out var live) && live.ValueKind == JsonValueKind.True)
            {
                throw new InvalidOperationException(L.T("error.live"));
            }

            var id = GetString(root, "id");
            if (!InputSafety.IsSafeVideoId(id)) throw new InvalidOperationException(L.T("error.unreadable"));
            var title = InputSafety.CleanSingleLine(GetString(root, "title"), 1_000, L.T("fallback.untitled"));
            var creator = InputSafety.CleanSingleLine(GetString(root, "channel") ?? GetString(root, "uploader"), 500, L.T("fallback.creator"));
            var duration = NormalizeDuration(GetDouble(root, "duration"));
            var uploadDate = InputSafety.CleanSingleLine(GetString(root, "upload_date"), 32, string.Empty);
            var thumbnail = InputSafety.SafeThumbnailUrl(GetString(root, "thumbnail"));
            var chapterCount = root.TryGetProperty("chapters", out var chapters) && chapters.ValueKind == JsonValueKind.Array
                ? Math.Clamp(chapters.GetArrayLength(), 0, 10_000)
                : 0;
            var canonicalUrl = InputSafety.CanonicalYouTubeVideoUrl(id!);

            var video = new VideoInfo(id!, canonicalUrl, title, creator, duration, uploadDate, thumbnail, chapterCount);
            return new InspectionResult(title, creator, thumbnail, new[] { video }, false);
        }
        catch (JsonException)
        {
            throw new InvalidOperationException(L.T("error.unreadable"));
        }
    }

    private static bool HasNonEmptyQueryParameter(Uri uri, string name)
    {
        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=');
            var key = equals >= 0 ? part[..equals] : part;
            if (!string.Equals(Uri.UnescapeDataString(key), name, StringComparison.OrdinalIgnoreCase)) continue;
            if (equals < 0 || equals == part.Length - 1) continue;
            var value = Uri.UnescapeDataString(part[(equals + 1)..]);
            if (InputSafety.IsSafeVideoId(value)) return true;
        }
        return false;
    }

    public async Task<DownloadResult> DownloadAsync(
        VideoInfo video,
        DownloadOptions options,
        IProgress<DownloadProgress> progress,
        CancellationToken cancellationToken)
    {
        EnsureReady();
        if (!InputSafety.IsSafeVideoId(video.Id))
            throw new InvalidOperationException(L.T("error.unreadable"));
        if (!TryValidateYouTubeVideoUrl(video.Url, out _, out var validationError))
            throw new InvalidOperationException(validationError);
        if (!Path.IsPathFullyQualified(options.OutputFolder))
            throw new InvalidOperationException(L.T("error.folderPath"));
        Directory.CreateDirectory(options.OutputFolder);

        var args = BaseArguments();
        args.AddRange(new[]
        {
            "--no-playlist",
            "--windows-filenames",
            "--no-overwrites",
            "--continue",
            "--retries", "10",
            "--fragment-retries", "10",
            "--retry-sleep", "exp=1:20",
            "--concurrent-fragments", "4",
            "--newline",
            "--no-colors",
            "--progress-template", "download:SVPROGRESS|%(progress._percent_str)s|%(progress._speed_str)s|%(progress._eta_str)s",
            "--progress-template", "postprocess:SVPOST|%(progress._percent_str)s|%(progress._eta_str)s",
            "--print", "after_move:SVFILE|%(filepath)s",
            "--download-archive", GetArchivePath(options),
            "-P", options.OutputFolder,
            "-o", "%(title).180B [%(id)s].%(ext)s",
            "-o", "chapter:%(title).130B [%(id)s]\\%(section_number)02d - %(section_title).100B.%(ext)s"
        });
        AddFormatArguments(args, options);

        if (options.EmbedMetadata) args.Add("--embed-metadata");
        if (options.EmbedThumbnail)
        {
            if (options.MediaKind == MediaKind.Audio && NormalizeFormat(options) != "wav")
            {
                args.Add("--embed-thumbnail");
                args.AddRange(new[] { "--convert-thumbnails", "jpg" });
            }
            else if (options.MediaKind == MediaKind.Video)
            {
                args.Add("--write-thumbnail");
                args.AddRange(new[] { "--convert-thumbnails", "jpg" });
            }
        }
        if (options.MediaKind == MediaKind.Audio && options.SplitChapters) args.Add("--split-chapters");
        if (options.SaveSidecars)
        {
            args.Add("--write-info-json");
            args.Add("--write-url-link");
        }
        args.Add(InputSafety.CanonicalYouTubeVideoUrl(video.Id));

        var skipped = false;
        string? outputPath = null;
        var recentError = new StringBuilder();

        var exitCode = await RunStreamingAsync(args, line =>
        {
            var boundedLine = line.Length > 32_768 ? line[..32_768] : line;
            var clean = AnsiRegex.Replace(boundedLine, string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(clean)) return;

            if (clean.StartsWith("SVPROGRESS|", StringComparison.Ordinal))
            {
                var pieces = clean.Split('|');
                var percent = pieces.Length > 1 ? ParsePercent(pieces[1]) : 0;
                var speed = pieces.Length > 2 ? pieces[2].Trim() : string.Empty;
                var eta = pieces.Length > 3 ? pieces[3].Trim() : string.Empty;
                var detail = string.Join(" · ", new[] { speed, string.IsNullOrWhiteSpace(eta) || eta == "NA" ? string.Empty : L.T("progress.eta", eta) }.Where(x => !string.IsNullOrWhiteSpace(x) && x != "NA"));
                progress.Report(new DownloadProgress(percent * 0.82, DownloadStage.Downloading, detail));
            }
            else if (clean.StartsWith("SVPOST|", StringComparison.Ordinal) ||
                     clean.Contains("[ExtractAudio]", StringComparison.OrdinalIgnoreCase) ||
                     clean.Contains("[Merger]", StringComparison.OrdinalIgnoreCase) ||
                     clean.Contains("[VideoConvertor]", StringComparison.OrdinalIgnoreCase) ||
                     clean.Contains("[VideoRemuxer]", StringComparison.OrdinalIgnoreCase))
            {
                var detail = options.MediaKind == MediaKind.Audio
                    ? L.T("progress.audioConvert", NormalizeFormat(options).ToUpperInvariant())
                    : L.T("progress.videoConvert", NormalizeFormat(options).ToUpperInvariant());
                progress.Report(new DownloadProgress(82, DownloadStage.Converting, detail, true));
            }
            else if (clean.StartsWith("SVFILE|", StringComparison.Ordinal))
            {
                outputPath = clean[7..].Trim();
                progress.Report(new DownloadProgress(99, DownloadStage.Finalizing, L.T("progress.finalFile"), true));
            }
            else if (clean.Contains("already been recorded in the archive", StringComparison.OrdinalIgnoreCase))
            {
                skipped = true;
                progress.Report(new DownloadProgress(100, DownloadStage.Skipped, L.T("progress.duplicate")));
            }
            else if (clean.Contains("[SplitChapters]", StringComparison.OrdinalIgnoreCase))
            {
                progress.Report(new DownloadProgress(98, DownloadStage.Finalizing, L.T("progress.split"), true));
            }
            else if (clean.Contains("[EmbedThumbnail]", StringComparison.OrdinalIgnoreCase))
            {
                progress.Report(new DownloadProgress(98, DownloadStage.Finalizing, L.T("progress.thumbnail"), true));
            }
            else if (clean.Contains("[Metadata]", StringComparison.OrdinalIgnoreCase))
            {
                progress.Report(new DownloadProgress(98, DownloadStage.Finalizing, L.T("progress.metadata"), true));
            }

            if (clean.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase) &&
                recentError.Length < MaximumRememberedErrorCharacters)
            {
                var remaining = MaximumRememberedErrorCharacters - recentError.Length;
                recentError.AppendLine(clean.Length <= remaining ? clean : clean[..remaining]);
            }
        }, cancellationToken);

        if (exitCode != 0)
        {
            throw new InvalidOperationException(FriendlyError(recentError.ToString()));
        }

        if (!skipped)
        {
            outputPath = OutputPathResolver.Resolve(
                options.OutputFolder,
                video.Id,
                NormalizeFormat(options),
                outputPath);
        }

        progress.Report(new DownloadProgress(100, skipped ? DownloadStage.Skipped : DownloadStage.Completed,
            skipped ? L.T("progress.duplicate") : L.T("progress.saved")));
        return new DownloadResult(skipped, outputPath);
    }

    internal static void AddFormatArguments(List<string> args, DownloadOptions options)
    {
        var format = NormalizeFormat(options);
        if (options.MediaKind == MediaKind.Audio)
        {
            args.AddRange(new[] { "-f", "bestaudio/best", "--extract-audio", "--audio-format", format });
            if (format != "wav") args.AddRange(new[] { "--audio-quality", NormalizeAudioQuality(options.AudioQuality) });
            return;
        }

        var quality = NormalizeVideoQuality(options.VideoQuality);
        var heightFilter = quality == "best" ? string.Empty : $"[height<=?{quality}]";
        var fallback = $"bv*{heightFilter}+ba/b{heightFilter}";
        switch (format)
        {
            case "mkv":
                args.AddRange(new[] { "-f", fallback, "--merge-output-format", "mkv", "--remux-video", "mkv" });
                break;
            case "webm":
                var webm = $"bv*[ext=webm]{heightFilter}+ba[ext=webm]/b[ext=webm]{heightFilter}/{fallback}";
                args.AddRange(new[] { "-f", webm, "--prefer-free-formats", "--merge-output-format", "webm", "--recode-video", "webm" });
                break;
            default:
                var mp4 = $"bv*[ext=mp4]{heightFilter}+ba[ext=m4a]/b[ext=mp4]{heightFilter}/{fallback}";
                args.AddRange(new[] { "-f", mp4, "--format-sort", quality == "best" ? "+codec:avc:m4a,ext:mp4:m4a" : $"res:{quality},+codec:avc:m4a,ext:mp4:m4a", "--merge-output-format", "mp4", "--recode-video", "mp4" });
                break;
        }
    }

    internal static string NormalizeFormat(DownloadOptions options)
    {
        var value = options.OutputFormat.Trim().ToLowerInvariant();
        var allowed = options.MediaKind == MediaKind.Video
            ? new[] { "mp4", "mkv", "webm" }
            : new[] { "mp3", "m4a", "opus", "wav" };
        return allowed.Contains(value, StringComparer.Ordinal) ? value : allowed[0];
    }

    private static string NormalizeVideoQuality(string value) => value.Trim().ToLowerInvariant() switch
    {
        "720" => "720",
        "1080" => "1080",
        "1440" => "1440",
        "2160" => "2160",
        _ => "best"
    };

    private static string NormalizeAudioQuality(string value) => value.Trim().ToUpperInvariant() switch
    {
        "128K" => "128K",
        "192K" => "192K",
        "320K" => "320K",
        _ => "256K"
    };

    private List<string> BaseArguments() => new()
    {
        "--ignore-config",
        "--no-plugin-dirs",
        "--socket-timeout", "30",
        "--ffmpeg-location", _tools.ToolDirectory,
        "--js-runtimes", $"deno:{_tools.DenoPath}"
    };

    private void EnsureReady()
    {
        if (!_tools.IsReady) throw new InvalidOperationException(L.T("error.engineRequired"));
    }

    private async Task<(int ExitCode, string Output, string Error)> RunCaptureAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        using var process = CreateProcess(arguments);
        process.Start();
        var outputTask = ReadBoundedAsync(process.StandardOutput, MaximumInspectionOutputCharacters, cancellationToken);
        var errorTask = ReadBoundedAsync(process.StandardError, MaximumInspectionErrorCharacters, cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }

        var output = await outputTask;
        var error = await errorTask;
        if (output.WasTruncated || error.WasTruncated)
            throw new InvalidDataException(L.T("error.unreadable"));
        return (process.ExitCode, output.Text, error.Text);
    }

    private async Task<int> RunStreamingAsync(IReadOnlyList<string> arguments, Action<string> onLine, CancellationToken cancellationToken)
    {
        using var process = CreateProcess(arguments);
        process.Start();
        var stdout = PumpLinesAsync(process.StandardOutput, onLine, cancellationToken);
        var stderr = PumpLinesAsync(process.StandardError, onLine, cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
            await Task.WhenAll(stdout, stderr);
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
    }

    private Process CreateProcess(IReadOnlyList<string> arguments)
    {
        var startInfo = new ProcessStartInfo(_tools.YtDlpPath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        startInfo.Environment["PYTHONIOENCODING"] = "utf-8";
        startInfo.Environment["PYTHONUTF8"] = "1";
        return new Process { StartInfo = startInfo, EnableRaisingEvents = true };
    }

    private static async Task PumpLinesAsync(StreamReader reader, Action<string> onLine, CancellationToken cancellationToken)
    {
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            onLine(line);
        }
    }

    private static async Task<BoundedText> ReadBoundedAsync(StreamReader reader, int maximumCharacters, CancellationToken cancellationToken)
    {
        var text = new StringBuilder(Math.Min(maximumCharacters, 64 * 1024));
        var buffer = new char[16 * 1024];
        var truncated = false;
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
        {
            var remaining = maximumCharacters - text.Length;
            if (remaining > 0) text.Append(buffer, 0, Math.Min(count, remaining));
            if (count > remaining) truncated = true;
        }
        return new BoundedText(text.ToString(), truncated);
    }

    private static void TryKill(Process process)
    {
        try { if (!process.HasExited) process.Kill(true); } catch { }
    }

    private static double ParsePercent(string value)
    {
        var cleaned = value.Trim().TrimEnd('%').Trim();
        return double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
    }

    private static double ParseProgressLine(string line)
    {
        var pieces = line.Split('|');
        return pieces.Length > 1 ? ParsePercent(pieces[1]) : 96;
    }

    private static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static double GetDouble(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) ? number : 0;

    private static double NormalizeDuration(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, 0, TimeSpan.FromDays(365).TotalSeconds) : 0;

    private static string FriendlyError(string raw)
    {
        var text = AnsiRegex.Replace(raw ?? string.Empty, string.Empty);
        if (text.Contains("Sign in to confirm", StringComparison.OrdinalIgnoreCase) || text.Contains("not a bot", StringComparison.OrdinalIgnoreCase))
            return L.T("error.signin");
        if (text.Contains("Private video", StringComparison.OrdinalIgnoreCase))
            return L.T("error.private");
        if (text.Contains("Video unavailable", StringComparison.OrdinalIgnoreCase))
            return L.T("error.unavailable");
        if (text.Contains("Unsupported URL", StringComparison.OrdinalIgnoreCase))
            return L.T("error.unsupported");

        var useful = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .LastOrDefault(line => line.Contains("ERROR", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(useful))
            return InputSafety.CleanSingleLine(useful.Replace("ERROR:", string.Empty, StringComparison.OrdinalIgnoreCase), 1_000, L.T("error.generic"));
        return L.T("error.generic");
    }

    private static string GetArchivePath(DownloadOptions options)
    {
        var format = NormalizeFormat(options);
        var kind = options.MediaKind == MediaKind.Video ? "video" : "audio";
        var current = Path.Combine(options.OutputFolder, $".voxvault-{kind}-{format}-archive.txt");
        if (options.MediaKind != MediaKind.Audio || format != "mp3" || File.Exists(current)) return current;

        var legacyVoxVault = Path.Combine(options.OutputFolder, ".voxvault-archive.txt");
        var legacyStoryVault = Path.Combine(options.OutputFolder, ".storyvault-archive.txt");
        if (File.Exists(legacyVoxVault)) return legacyVoxVault;
        return File.Exists(legacyStoryVault) ? legacyStoryVault : current;
    }

    private sealed record BoundedText(string Text, bool WasTruncated);
}
