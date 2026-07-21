using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace VoxVaultMP3;

public sealed record ToolInstallProgress(double Percent, string Message);

public sealed class ToolManager
{
    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly string PrimaryToolDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxVaultMP3", "Tools");
    private static readonly string LegacyToolDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StoryVaultMP3", "Tools");

    public string ToolDirectory => IsToolSetReady(PrimaryToolDirectory)
        ? PrimaryToolDirectory
        : IsToolSetReady(LegacyToolDirectory) ? LegacyToolDirectory : PrimaryToolDirectory;

    public string YtDlpPath => Path.Combine(ToolDirectory, "yt-dlp.exe");
    public string DenoPath => Path.Combine(ToolDirectory, "deno.exe");
    public string FfmpegPath => Path.Combine(ToolDirectory, "ffmpeg.exe");
    public string FfprobePath => Path.Combine(ToolDirectory, "ffprobe.exe");

    public bool IsReady => IsToolSetReady(ToolDirectory);

    public string MissingToolsDescription
    {
        get
        {
            var missing = new List<string>();
            if (!File.Exists(YtDlpPath)) missing.Add("yt-dlp");
            if (!File.Exists(DenoPath)) missing.Add("Deno");
            if (!File.Exists(FfmpegPath) || !File.Exists(FfprobePath)) missing.Add("FFmpeg");
            return missing.Count == 0 ? "All components installed" : $"Missing: {string.Join(", ", missing)}";
        }
    }

    public async Task InstallOrUpdateAsync(IProgress<ToolInstallProgress> progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(PrimaryToolDirectory);
        var staging = Path.Combine(PrimaryToolDirectory, $"install-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);

        try
        {
            var ytDlpTemp = Path.Combine(staging, "yt-dlp.exe");
            var ytDlpAsset = await GetReleaseAssetAsync("yt-dlp/yt-dlp", "yt-dlp.exe", cancellationToken);
            await DownloadAsync(ytDlpAsset, ytDlpTemp, 0, 12, "Downloading yt-dlp", progress, cancellationToken);

            var denoZip = Path.Combine(staging, "deno.zip");
            var denoAsset = await GetReleaseAssetAsync("denoland/deno", "deno-x86_64-pc-windows-msvc.zip", cancellationToken);
            await DownloadAsync(denoAsset, denoZip, 12, 22, "Downloading Deno", progress, cancellationToken);
            var denoExtract = Path.Combine(staging, "deno");
            ZipFile.ExtractToDirectory(denoZip, denoExtract);
            var denoTemp = FindRequiredFile(denoExtract, "deno.exe");

            var ffmpegZip = Path.Combine(staging, "ffmpeg.zip");
            var ffmpegAsset = await GetReleaseAssetAsync("yt-dlp/FFmpeg-Builds", "ffmpeg-master-latest-win64-gpl.zip", cancellationToken);
            await DownloadAsync(ffmpegAsset, ffmpegZip, 22, 94, "Downloading FFmpeg", progress, cancellationToken);
            progress.Report(new ToolInstallProgress(95, "Unpacking FFmpeg…"));
            var ffmpegExtract = Path.Combine(staging, "ffmpeg");
            ZipFile.ExtractToDirectory(ffmpegZip, ffmpegExtract);
            var ffmpegTemp = FindRequiredFile(ffmpegExtract, "ffmpeg.exe");
            var ffprobeTemp = FindRequiredFile(ffmpegExtract, "ffprobe.exe");

            progress.Report(new ToolInstallProgress(98, "Activating media engine…"));
            File.Copy(ytDlpTemp, Path.Combine(PrimaryToolDirectory, "yt-dlp.exe"), true);
            File.Copy(denoTemp, Path.Combine(PrimaryToolDirectory, "deno.exe"), true);
            File.Copy(ffmpegTemp, Path.Combine(PrimaryToolDirectory, "ffmpeg.exe"), true);
            File.Copy(ffprobeTemp, Path.Combine(PrimaryToolDirectory, "ffprobe.exe"), true);

            progress.Report(new ToolInstallProgress(100, "Media engine is ready"));
        }
        finally
        {
            try { Directory.Delete(staging, true); } catch { }
        }
    }

    public async Task<string> GetVersionSummaryAsync()
    {
        if (!IsReady) return MissingToolsDescription;
        var version = await ReadFirstLineAsync(YtDlpPath, "--version");
        return string.IsNullOrWhiteSpace(version)
            ? "yt-dlp, FFmpeg, and Deno installed"
            : $"yt-dlp {version} · FFmpeg · Deno";
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("VoxVaultMP3/1.2");
        return client;
    }

    private static async Task DownloadAsync(
        ReleaseAsset asset,
        string destination,
        double startPercent,
        double endPercent,
        string label,
        IProgress<ToolInstallProgress> progress,
        CancellationToken cancellationToken)
    {
        using var response = await Http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var target = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 128, true);
        var buffer = new byte[1024 * 128];
        long downloaded = 0;
        int count;
        while ((count = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
            downloaded += count;
            var ratio = total is > 0 ? downloaded / (double)total.Value : 0;
            var percent = startPercent + (endPercent - startPercent) * ratio;
            var sizeText = total is > 0
                ? $"{downloaded / 1048576d:0.0} / {total.Value / 1048576d:0.0} MB"
                : $"{downloaded / 1048576d:0.0} MB";
            progress.Report(new ToolInstallProgress(percent, $"{label} · {sizeText}"));
        }
        await target.FlushAsync(cancellationToken);
        target.Close();

        await using var downloadedFile = File.OpenRead(destination);
        var actualDigest = Convert.ToHexString(await SHA256.HashDataAsync(downloadedFile, cancellationToken)).ToLowerInvariant();
        if (!CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(actualDigest),
                Convert.FromHexString(asset.Sha256)))
        {
            throw new InvalidDataException($"Security check failed for {asset.Name}: the SHA-256 digest does not match GitHub's release metadata.");
        }
        progress.Report(new ToolInstallProgress(endPercent, $"{label} · integrity verified"));
    }

    private static async Task<ReleaseAsset> GetReleaseAssetAsync(string repository, string assetName, CancellationToken cancellationToken)
    {
        using var response = await Http.GetAsync($"https://api.github.com/repos/{repository}/releases/latest", cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        foreach (var asset in document.RootElement.GetProperty("assets").EnumerateArray())
        {
            if (!string.Equals(asset.GetProperty("name").GetString(), assetName, StringComparison.Ordinal)) continue;
            var url = asset.GetProperty("browser_download_url").GetString();
            var digest = asset.TryGetProperty("digest", out var digestValue) ? digestValue.GetString() : null;
            if (string.IsNullOrWhiteSpace(url) || digest is null || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"GitHub did not publish a SHA-256 digest for {repository}/{assetName}; setup was stopped for safety.");
            return new ReleaseAsset(assetName, url, digest[7..]);
        }
        throw new FileNotFoundException($"GitHub's latest {repository} release does not contain {assetName}.");
    }

    private static bool IsToolSetReady(string directory) =>
        File.Exists(Path.Combine(directory, "yt-dlp.exe")) &&
        File.Exists(Path.Combine(directory, "deno.exe")) &&
        File.Exists(Path.Combine(directory, "ffmpeg.exe")) &&
        File.Exists(Path.Combine(directory, "ffprobe.exe"));

    private sealed record ReleaseAsset(string Name, string Url, string Sha256);

    private static string FindRequiredFile(string directory, string fileName) =>
        Directory.EnumerateFiles(directory, fileName, SearchOption.AllDirectories).FirstOrDefault()
        ?? throw new FileNotFoundException($"The downloaded package did not contain {fileName}.");

    private static async Task<string> ReadFirstLineAsync(string executable, string argument)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo(executable, argument)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                }
            };
            process.Start();
            var line = await process.StandardOutput.ReadLineAsync();
            await process.WaitForExitAsync();
            return line ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }
}
