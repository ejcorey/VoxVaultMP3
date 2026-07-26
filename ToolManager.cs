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
    private const long MaximumAssetBytes = 1024L * 1024 * 1024;
    private const long MaximumExtractedBytes = 4L * 1024 * 1024 * 1024;
    private const int MaximumReleaseMetadataBytes = 4 * 1024 * 1024;
    private const int MaximumArchiveEntries = 50_000;
    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly string PrimaryToolDirectory = Path.Combine(SettingsStore.DataDirectory, "Tools");
    private static readonly string LegacyVoxVaultToolDirectory = Path.Combine(SettingsStore.LegacyVoxVaultDirectory, "Tools");
    private static readonly string LegacyStoryVaultToolDirectory = Path.Combine(SettingsStore.LegacyStoryVaultDirectory, "Tools");

    public string ToolDirectory => IsToolSetReady(PrimaryToolDirectory)
        ? PrimaryToolDirectory
        : IsToolSetReady(LegacyVoxVaultToolDirectory) ? LegacyVoxVaultToolDirectory
        : IsToolSetReady(LegacyStoryVaultToolDirectory) ? LegacyStoryVaultToolDirectory
        : PrimaryToolDirectory;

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
            return missing.Count == 0 ? L.T("engine.allInstalled") : L.T("engine.missing", string.Join(", ", missing));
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
            await DownloadAsync(ytDlpAsset, ytDlpTemp, 0, 12, L.T("engine.downloadYtdlp"), progress, cancellationToken);

            var denoZip = Path.Combine(staging, "deno.zip");
            var denoAsset = await GetReleaseAssetAsync("denoland/deno", "deno-x86_64-pc-windows-msvc.zip", cancellationToken);
            await DownloadAsync(denoAsset, denoZip, 12, 22, L.T("engine.downloadDeno"), progress, cancellationToken);
            var denoExtract = Path.Combine(staging, "deno");
            ExtractVerifiedArchive(denoZip, denoExtract);
            var denoTemp = FindRequiredFile(denoExtract, "deno.exe");

            var ffmpegZip = Path.Combine(staging, "ffmpeg.zip");
            var ffmpegAsset = await GetReleaseAssetAsync("yt-dlp/FFmpeg-Builds", "ffmpeg-master-latest-win64-gpl.zip", cancellationToken);
            await DownloadAsync(ffmpegAsset, ffmpegZip, 22, 94, L.T("engine.downloadFfmpeg"), progress, cancellationToken);
            progress.Report(new ToolInstallProgress(95, L.T("engine.unpackFfmpeg")));
            var ffmpegExtract = Path.Combine(staging, "ffmpeg");
            ExtractVerifiedArchive(ffmpegZip, ffmpegExtract);
            var ffmpegTemp = FindRequiredFile(ffmpegExtract, "ffmpeg.exe");
            var ffprobeTemp = FindRequiredFile(ffmpegExtract, "ffprobe.exe");

            progress.Report(new ToolInstallProgress(98, L.T("engine.activating")));
            File.Copy(ytDlpTemp, Path.Combine(PrimaryToolDirectory, "yt-dlp.exe"), true);
            File.Copy(denoTemp, Path.Combine(PrimaryToolDirectory, "deno.exe"), true);
            File.Copy(ffmpegTemp, Path.Combine(PrimaryToolDirectory, "ffmpeg.exe"), true);
            File.Copy(ffprobeTemp, Path.Combine(PrimaryToolDirectory, "ffprobe.exe"), true);

            progress.Report(new ToolInstallProgress(100, L.T("engine.readyMessage")));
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
            ? L.T("engine.installedSummary")
            : $"yt-dlp {version} · FFmpeg · Deno";
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("VoxVaultMedia/2.2.2");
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
        if (!IsAllowedDownloadUri(response.RequestMessage?.RequestUri, allowGitHubCdn: true))
            throw new InvalidDataException(L.T("engine.downloadHostInvalid", asset.Name));

        var total = response.Content.Headers.ContentLength;
        if (total is > MaximumAssetBytes || total is > 0 && total != asset.Size)
            throw new InvalidDataException(L.T("engine.assetSizeInvalid", asset.Name));
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var target = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 128, true);
        var buffer = new byte[1024 * 128];
        long downloaded = 0;
        int count;
        while ((count = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
            downloaded += count;
            if (downloaded > asset.Size || downloaded > MaximumAssetBytes)
                throw new InvalidDataException(L.T("engine.assetSizeInvalid", asset.Name));
            var ratio = total is > 0 ? downloaded / (double)total.Value : 0;
            var percent = startPercent + (endPercent - startPercent) * ratio;
            var sizeText = total is > 0
                ? $"{downloaded / 1048576d:0.0} / {total.Value / 1048576d:0.0} MB"
                : $"{downloaded / 1048576d:0.0} MB";
            progress.Report(new ToolInstallProgress(percent, $"{label} · {sizeText}"));
        }
        await target.FlushAsync(cancellationToken);
        target.Close();
        if (downloaded != asset.Size)
            throw new InvalidDataException(L.T("engine.assetSizeInvalid", asset.Name));

        await using var downloadedFile = File.OpenRead(destination);
        var actualDigest = Convert.ToHexString(await SHA256.HashDataAsync(downloadedFile, cancellationToken)).ToLowerInvariant();
        if (!CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(actualDigest),
                Convert.FromHexString(asset.Sha256)))
        {
            throw new InvalidDataException(L.T("engine.securityFailed", asset.Name));
        }
        progress.Report(new ToolInstallProgress(endPercent, L.T("engine.integrityVerified", label)));
    }

    private static async Task<ReleaseAsset> GetReleaseAssetAsync(string repository, string assetName, CancellationToken cancellationToken)
    {
        using var response = await Http.GetAsync($"https://api.github.com/repos/{repository}/releases/latest", HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > MaximumReleaseMetadataBytes)
            throw new InvalidDataException(L.T("engine.releaseMetadataInvalid"));
        var metadata = await ReadLimitedBytesAsync(response.Content, MaximumReleaseMetadataBytes, cancellationToken);
        using var document = JsonDocument.Parse(metadata, new JsonDocumentOptions { MaxDepth = 32 });
        foreach (var asset in document.RootElement.GetProperty("assets").EnumerateArray())
        {
            if (!string.Equals(asset.GetProperty("name").GetString(), assetName, StringComparison.Ordinal)) continue;
            var url = asset.GetProperty("browser_download_url").GetString();
            var digest = asset.TryGetProperty("digest", out var digestValue) ? digestValue.GetString() : null;
            var size = asset.TryGetProperty("size", out var sizeValue) && sizeValue.TryGetInt64(out var parsedSize) ? parsedSize : 0;
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var assetUri) ||
                !IsAllowedDownloadUri(assetUri, allowGitHubCdn: false) ||
                size <= 0 || size > MaximumAssetBytes || digest is null ||
                !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ||
                digest.Length != 71 || !digest.AsSpan(7).ToString().All(Uri.IsHexDigit))
                throw new InvalidDataException(L.T("engine.digestMissing", repository, assetName));
            return new ReleaseAsset(assetName, assetUri.AbsoluteUri, digest[7..].ToLowerInvariant(), size);
        }
        throw new FileNotFoundException(L.T("engine.assetMissing", repository, assetName));
    }

    private static bool IsToolSetReady(string directory) =>
        File.Exists(Path.Combine(directory, "yt-dlp.exe")) &&
        File.Exists(Path.Combine(directory, "deno.exe")) &&
        File.Exists(Path.Combine(directory, "ffmpeg.exe")) &&
        File.Exists(Path.Combine(directory, "ffprobe.exe"));

    private sealed record ReleaseAsset(string Name, string Url, string Sha256, long Size);

    private static string FindRequiredFile(string directory, string fileName)
    {
        var matches = Directory.EnumerateFiles(directory, fileName, SearchOption.AllDirectories).Take(2).ToList();
        return matches.Count == 1
            ? matches[0]
            : throw new FileNotFoundException(L.T("engine.packageMissing", fileName));
    }

    internal static void ExtractVerifiedArchive(string zipPath, string destination)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        if (archive.Entries.Count > MaximumArchiveEntries)
            throw new InvalidDataException(L.T("engine.archiveInvalid"));

        var destinationRoot = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        long totalLength = 0;
        foreach (var entry in archive.Entries)
        {
            totalLength = checked(totalLength + entry.Length);
            if (totalLength > MaximumExtractedBytes ||
                entry.Length > 64L * 1024 * 1024 && entry.CompressedLength > 0 && entry.Length / entry.CompressedLength > 1_000 ||
                ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                throw new InvalidDataException(L.T("engine.archiveInvalid"));

            var target = Path.GetFullPath(Path.Combine(destinationRoot, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(destinationRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(L.T("engine.archiveInvalid"));
        }

        Directory.CreateDirectory(destination);
        archive.ExtractToDirectory(destination);
    }

    internal static bool IsAllowedDownloadUri(Uri? uri, bool allowGitHubCdn)
    {
        if (uri is null || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo)) return false;
        var host = uri.IdnHost.ToLowerInvariant();
        if (host == "github.com") return true;
        return allowGitHubCdn && (host == "objects.githubusercontent.com" ||
                                  host.EndsWith(".objects.githubusercontent.com", StringComparison.Ordinal) ||
                                  host == "release-assets.githubusercontent.com" ||
                                  host.EndsWith(".release-assets.githubusercontent.com", StringComparison.Ordinal));
    }

    private static async Task<byte[]> ReadLimitedBytesAsync(HttpContent content, int maximumBytes, CancellationToken cancellationToken)
    {
        await using var source = await content.ReadAsStreamAsync(cancellationToken);
        using var target = new MemoryStream(Math.Min(maximumBytes, 64 * 1024));
        var buffer = new byte[32 * 1024];
        int count;
        while ((count = await source.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
        {
            if (target.Length + count > maximumBytes)
                throw new InvalidDataException(L.T("engine.releaseMetadataInvalid"));
            await target.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
        }
        return target.ToArray();
    }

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
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                var line = await process.StandardOutput.ReadLineAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                return line ?? string.Empty;
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(true); } catch { }
                return string.Empty;
            }
        }
        catch
        {
            return string.Empty;
        }
    }
}
