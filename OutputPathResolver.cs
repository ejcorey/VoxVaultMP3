using System.IO;

namespace VoxVaultMP3;

internal static class OutputPathResolver
{
    public static bool IsCandidatePath(string videoId, string? path)
    {
        if (!InputSafety.IsSafeVideoId(videoId) || !QueueItem.IsSupportedMediaPath(path)) return false;
        try
        {
            return Path.GetFileNameWithoutExtension(path!)
                .EndsWith($" [{videoId}]", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static string? Resolve(
        string? outputFolder,
        string videoId,
        string? outputFormat,
        string? reportedPath)
    {
        if (string.IsNullOrWhiteSpace(outputFolder) ||
            !InputSafety.IsSafeVideoId(videoId) ||
            string.IsNullOrWhiteSpace(outputFormat) ||
            videoId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return null;

        try
        {
            var folder = Path.GetFullPath(outputFolder);
            var extension = "." + outputFormat.Trim().TrimStart('.').ToLowerInvariant();
            var probePath = Path.Combine(folder, $"probe{extension}");
            if (!Directory.Exists(folder) || !QueueItem.IsSupportedMediaPath(probePath)) return null;

            // The output template always ends in the immutable YouTube ID. Resolve the
            // real filesystem entry instead of trusting a Unicode-sensitive console line.
            var expectedSuffix = $" [{videoId}]{extension}";
            if (IsCandidatePath(videoId, reportedPath) && File.Exists(reportedPath) &&
                Path.GetFileName(reportedPath).EndsWith(expectedSuffix, StringComparison.OrdinalIgnoreCase))
                return Path.GetFullPath(reportedPath);

            return Directory.EnumerateFiles(folder, $"*{extension}", SearchOption.TopDirectoryOnly)
                .Where(path => Path.GetFileName(path).EndsWith(expectedSuffix, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
