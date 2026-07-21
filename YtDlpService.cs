using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VoxVaultMP3;

public sealed class YtDlpService
{
    private static readonly Regex AnsiRegex = new("\\x1B(?:[@-Z\\\\-_]|\\[[0-?]*[ -/]*[@-~])", RegexOptions.Compiled);
    private readonly ToolManager _tools;

    public YtDlpService(ToolManager tools) => _tools = tools;

    public static bool TryValidateYouTubeVideoUrl(string input, out Uri? uri, out string error)
    {
        uri = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
        {
            error = "Paste a YouTube video URL first.";
            return false;
        }

        if (!Uri.TryCreate(input.Trim(), UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp))
        {
            error = "That does not look like a complete web URL.";
            return false;
        }

        var host = parsed.Host.ToLowerInvariant();
        var isYouTube = host is "youtu.be" or "www.youtu.be" or "youtube.com" or "www.youtube.com" or "m.youtube.com" or "music.youtube.com";
        if (!isYouTube)
        {
            error = "VoxVault accepts YouTube video URLs only.";
            return false;
        }

        var path = parsed.AbsolutePath.Trim('/').ToLowerInvariant();
        if (path.StartsWith("channel/") || path.StartsWith("@") || path.StartsWith("user/"))
        {
            error = "Paste a direct video or playlist URL, not a channel URL.";
            return false;
        }

        if (host.EndsWith("youtube.com", StringComparison.Ordinal) &&
            !(path is "watch" or "playlist" || path.StartsWith("shorts/") || path.StartsWith("live/") || path.StartsWith("embed/")))
        {
            error = "Paste a direct YouTube video or playlist URL.";
            return false;
        }

        if (host.EndsWith("youtube.com", StringComparison.Ordinal) && path == "watch" &&
            !HasQueryParameter(parsed, "v") && !HasQueryParameter(parsed, "list"))
        {
            error = "This watch URL is missing its video or playlist ID.";
            return false;
        }

        if (host.EndsWith("youtube.com", StringComparison.Ordinal) && path == "playlist" &&
            !HasQueryParameter(parsed, "list"))
        {
            error = "This playlist URL is missing its playlist ID.";
            return false;
        }

        if (host.EndsWith("youtu.be", StringComparison.Ordinal) && string.IsNullOrWhiteSpace(path))
        {
            error = "This shortened URL is missing its video ID.";
            return false;
        }

        uri = parsed;
        return true;
    }

    public static bool IsPlaylistUrl(Uri uri) =>
        uri.AbsolutePath.Trim('/').Equals("playlist", StringComparison.OrdinalIgnoreCase) ||
        HasQueryParameter(uri, "list");

    public async Task<InspectionResult> InspectAsync(string url, CancellationToken cancellationToken)
    {
        EnsureReady();
        var uri = new Uri(url);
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
        args.Add(url);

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
                    throw new InvalidOperationException("YouTube did not return any readable playlist entries.");
                if (entries.GetArrayLength() > 1000)
                    throw new InvalidOperationException("This playlist contains more than 1,000 entries. Split it into smaller playlists so the queue remains responsive and reviewable.");

                var playlistTitle = GetString(root, "title") ?? "YouTube playlist";
                var playlistCreator = GetString(root, "channel") ?? GetString(root, "uploader") ?? "YouTube playlist";
                var videos = new List<VideoInfo>();
                foreach (var entry in entries.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Object) continue;
                    var entryId = GetString(entry, "id");
                    if (string.IsNullOrWhiteSpace(entryId)) continue;
                    var entryTitle = GetString(entry, "title") ?? $"Video {videos.Count + 1}";
                    var availability = GetString(entry, "availability");
                    if (entryTitle is "[Private video]" or "[Deleted video]" || availability is "private" or "needs_auth") continue;
                    var entryCreator = GetString(entry, "channel") ?? GetString(entry, "uploader") ?? playlistCreator;
                    var entryDuration = GetDouble(entry, "duration");
                    var entryThumbnail = GetString(entry, "thumbnail");
                    var entryUrl = GetString(entry, "webpage_url") ?? GetString(entry, "url");
                    if (!Uri.TryCreate(entryUrl, UriKind.Absolute, out _))
                        entryUrl = $"https://www.youtube.com/watch?v={Uri.EscapeDataString(entryId)}";
                    videos.Add(new VideoInfo(entryId, entryUrl!, entryTitle, entryCreator, entryDuration, GetString(entry, "upload_date"), entryThumbnail, 0));
                }

                if (videos.Count == 0)
                    throw new InvalidOperationException("This playlist has no available videos to queue.");

                var playlistThumbnail = GetString(root, "thumbnail") ?? videos.FirstOrDefault(video => !string.IsNullOrWhiteSpace(video.ThumbnailUrl))?.ThumbnailUrl;
                return new InspectionResult(playlistTitle, playlistCreator, playlistThumbnail, videos, true);
            }

            if (root.TryGetProperty("is_live", out var live) && live.ValueKind == JsonValueKind.True)
            {
                throw new InvalidOperationException("Live streams are not supported. Use the replay URL after the stream ends.");
            }

            var id = GetString(root, "id") ?? throw new InvalidOperationException("YouTube did not return a video ID.");
            var title = GetString(root, "title") ?? "Untitled video";
            var creator = GetString(root, "channel") ?? GetString(root, "uploader") ?? "Unknown creator";
            var duration = GetDouble(root, "duration");
            var uploadDate = GetString(root, "upload_date");
            var thumbnail = GetString(root, "thumbnail");
            var chapterCount = root.TryGetProperty("chapters", out var chapters) && chapters.ValueKind == JsonValueKind.Array
                ? chapters.GetArrayLength()
                : 0;
            var canonicalUrl = GetString(root, "webpage_url") ?? url;

            var video = new VideoInfo(id, canonicalUrl, title, creator, duration, uploadDate, thumbnail, chapterCount);
            return new InspectionResult(title, creator, thumbnail, new[] { video }, false);
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("YouTube returned an unreadable response. Update the media engine and try again.");
        }
    }

    private static bool HasQueryParameter(Uri uri, string name)
    {
        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=');
            var key = equals >= 0 ? part[..equals] : part;
            if (string.Equals(Uri.UnescapeDataString(key), name, StringComparison.OrdinalIgnoreCase)) return true;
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
            "--download-archive", GetArchivePath(options.OutputFolder),
            "-P", options.OutputFolder,
            "-o", "%(title).180B [%(id)s].%(ext)s",
            "-o", "chapter:%(title).130B [%(id)s]\\%(section_number)02d - %(section_title).100B.%(ext)s",
            "-f", "bestaudio/best",
            "--extract-audio",
            "--audio-format", "mp3",
            "--audio-quality", options.Quality
        });

        if (options.EmbedMetadata) args.Add("--embed-metadata");
        if (options.EmbedThumbnail)
        {
            args.Add("--embed-thumbnail");
            args.AddRange(new[] { "--convert-thumbnails", "jpg" });
        }
        if (options.SplitChapters) args.Add("--split-chapters");
        if (options.SaveSidecars)
        {
            args.Add("--write-info-json");
            args.Add("--write-url-link");
        }
        args.Add(video.Url);

        var skipped = false;
        string? outputPath = null;
        var recentError = new StringBuilder();

        var exitCode = await RunStreamingAsync(args, line =>
        {
            var clean = AnsiRegex.Replace(line, string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(clean)) return;

            if (clean.StartsWith("SVPROGRESS|", StringComparison.Ordinal))
            {
                var pieces = clean.Split('|');
                var percent = pieces.Length > 1 ? ParsePercent(pieces[1]) : 0;
                var speed = pieces.Length > 2 ? pieces[2].Trim() : string.Empty;
                var eta = pieces.Length > 3 ? pieces[3].Trim() : string.Empty;
                var detail = string.Join(" · ", new[] { speed, string.IsNullOrWhiteSpace(eta) || eta == "NA" ? string.Empty : $"ETA {eta}" }.Where(x => !string.IsNullOrWhiteSpace(x) && x != "NA"));
                progress.Report(new DownloadProgress(percent * 0.82, "Downloading", detail));
            }
            else if (clean.StartsWith("SVPOST|", StringComparison.Ordinal) ||
                     clean.Contains("[ExtractAudio]", StringComparison.OrdinalIgnoreCase))
            {
                progress.Report(new DownloadProgress(82, "Converting", "Starting MP3 conversion", true));
            }
            else if (clean.StartsWith("SVFILE|", StringComparison.Ordinal))
            {
                outputPath = clean[7..].Trim();
                progress.Report(new DownloadProgress(99, "Finalizing", "Writing final file", true));
            }
            else if (clean.Contains("already been recorded in the archive", StringComparison.OrdinalIgnoreCase))
            {
                skipped = true;
                progress.Report(new DownloadProgress(100, "Skipped", "Already in archive"));
            }
            else if (clean.Contains("[SplitChapters]", StringComparison.OrdinalIgnoreCase))
            {
                progress.Report(new DownloadProgress(98, "Finalizing", "Splitting chapter tracks", true));
            }
            else if (clean.Contains("[EmbedThumbnail]", StringComparison.OrdinalIgnoreCase))
            {
                progress.Report(new DownloadProgress(98, "Finalizing", "Embedding cover art", true));
            }
            else if (clean.Contains("[Metadata]", StringComparison.OrdinalIgnoreCase))
            {
                progress.Report(new DownloadProgress(98, "Finalizing", "Writing title and source metadata", true));
            }

            if (clean.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase))
            {
                recentError.AppendLine(clean);
            }
        }, cancellationToken);

        if (exitCode != 0)
        {
            throw new InvalidOperationException(FriendlyError(recentError.ToString()));
        }

        progress.Report(new DownloadProgress(100, skipped ? "Skipped" : "Completed", skipped ? "Already in archive" : "Saved"));
        return new DownloadResult(skipped, outputPath);
    }

    private List<string> BaseArguments() => new()
    {
        "--ignore-config",
        "--ffmpeg-location", _tools.ToolDirectory,
        "--js-runtimes", $"deno:{_tools.DenoPath}"
    };

    private void EnsureReady()
    {
        if (!_tools.IsReady) throw new InvalidOperationException("Set up the media engine before inspecting or downloading a URL.");
    }

    private async Task<(int ExitCode, string Output, string Error)> RunCaptureAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        using var process = CreateProcess(arguments);
        process.Start();
        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }

        return (process.ExitCode, await outputTask, await errorTask);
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
        return new Process { StartInfo = startInfo, EnableRaisingEvents = true };
    }

    private static async Task PumpLinesAsync(StreamReader reader, Action<string> onLine, CancellationToken cancellationToken)
    {
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            onLine(line);
        }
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

    private static string FriendlyError(string raw)
    {
        var text = AnsiRegex.Replace(raw ?? string.Empty, string.Empty);
        if (text.Contains("Sign in to confirm", StringComparison.OrdinalIgnoreCase) || text.Contains("not a bot", StringComparison.OrdinalIgnoreCase))
            return "YouTube asked for sign-in verification. Try updating the media engine, or use a public video that does not require an account.";
        if (text.Contains("Private video", StringComparison.OrdinalIgnoreCase))
            return "This video is private. VoxVault currently supports URLs accessible without account sign-in.";
        if (text.Contains("Video unavailable", StringComparison.OrdinalIgnoreCase))
            return "That video is unavailable in your region or has been removed.";
        if (text.Contains("Unsupported URL", StringComparison.OrdinalIgnoreCase))
            return "The URL is not a supported YouTube video URL.";

        var useful = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .LastOrDefault(line => line.Contains("ERROR", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(useful)) return useful.Replace("ERROR:", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
        return "The media engine could not complete this request. Check your connection, update the engine, and try again.";
    }

    private static string GetArchivePath(string outputFolder)
    {
        var current = Path.Combine(outputFolder, ".voxvault-archive.txt");
        var legacy = Path.Combine(outputFolder, ".storyvault-archive.txt");
        return File.Exists(current) || !File.Exists(legacy) ? current : legacy;
    }
}
