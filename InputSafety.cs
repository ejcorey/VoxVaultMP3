using System.Text;
using System.Text.RegularExpressions;

namespace VoxVaultMP3;

internal static partial class InputSafety
{
    [GeneratedRegex("^[A-Za-z0-9_-]{1,128}$", RegexOptions.CultureInvariant)]
    private static partial Regex VideoIdRegex();

    public static bool IsSafeVideoId(string? value) =>
        !string.IsNullOrWhiteSpace(value) && VideoIdRegex().IsMatch(value);

    public static string CanonicalYouTubeVideoUrl(string videoId) =>
        $"https://www.youtube.com/watch?v={Uri.EscapeDataString(videoId)}";

    public static string CleanSingleLine(string? value, int maximumLength, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        var result = new StringBuilder(Math.Min(value.Length, maximumLength));
        var pendingSpace = false;
        foreach (var character in value)
        {
            if (char.IsWhiteSpace(character) || char.IsControl(character) || character is '\u2028' or '\u2029')
            {
                pendingSpace = result.Length > 0;
                continue;
            }

            if (pendingSpace && result.Length < maximumLength) result.Append(' ');
            pendingSpace = false;
            if (result.Length >= maximumLength) break;
            result.Append(character);
        }

        var cleaned = result.ToString().Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? fallback : cleaned;
    }

    public static string? SafeThumbnailUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 2_048 ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort ||
            !string.IsNullOrEmpty(uri.UserInfo))
            return null;

        var host = uri.IdnHost.ToLowerInvariant();
        return IsHostOrSubdomain(host, "ytimg.com") ||
               IsHostOrSubdomain(host, "ggpht.com") ||
               IsHostOrSubdomain(host, "googleusercontent.com") ||
               IsHostOrSubdomain(host, "youtube.com")
            ? uri.AbsoluteUri
            : null;
    }

    private static bool IsHostOrSubdomain(string host, string parent) =>
        host.Equals(parent, StringComparison.Ordinal) ||
        host.EndsWith('.' + parent, StringComparison.Ordinal);
}
