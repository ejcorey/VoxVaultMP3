# VoxVault Media

**한국어를 기본으로 제공하는 Windows용 YouTube 영상·음원 보관 도구입니다. English is available from the language menu.**

Paste a direct YouTube video or playlist URL, choose **Video** or **Audio only**, and process the queue one item at a time. The app has no keyword search, channel scraping, advertising, analytics, or account system.

> Download only videos you created or have permission to archive. VoxVault does not bypass DRM, private-video access, sign-in, account permissions, or regional restrictions.

## Formats

- **Video:** MP4 (recommended), MKV, WebM
- **Video quality:** Best available, 4K, 1440p, 1080p (default), 720p
- **Audio only:** MP3 (recommended), M4A, Opus, WAV
- **Audio quality:** 128, 192, 256 (default), or 320 kbps; WAV is uncompressed and ignores this setting

MP4 prefers broadly compatible H.264/AAC media and uses FFmpeg when remuxing or conversion is required. MKV prioritizes preservation; WebM favors open WebM streams. Actual availability depends on the source video.

## Windows editions

- **Standalone:** `VoxVaultMedia-Standalone.exe`; includes the .NET 8 desktop runtime for 64-bit Windows 10/11.
- **Lite:** `VoxVaultMedia-Lite.exe`; smaller, but requires the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0).

Both editions have identical app features. On first use, select **설치 / Set up** to install yt-dlp, FFmpeg, and Deno. Existing VoxVault MP3 and StoryVault settings/tools are detected automatically.

## Highlights

- Korean-first interface with an immediate Korean/English selector.
- First-run three-step guide with a permanent **Quick guide** button; engine setup can start directly from the guide.
- About section showing author **U Bin Kim / 김유빈**, the app version, and the first time VoxVault was opened on that PC.
- Direct video and playlist URLs; playlists expand in order up to 1,000 entries, with a 5,000-item session safety ceiling.
- Beginner-oriented Video/Audio, format, and quality choices with recommended defaults.
- Sequential long-form queue with exact **done / remaining** counts and outcome breakdowns.
- **Reset totals** clears completed/failed/cancelled session accounting after confirmation without deleting downloaded media, duplicate archives, or waiting work.
- Safe pause between items and queue recovery after app exit, crash, Windows shutdown, or reboot.
- Partial `.part` download reuse when supported by yt-dlp.
- Measured network progress followed by an animated conversion/finalization state instead of a fake percentage.
- Activity heartbeat and a **Possibly stalled** warning after 90 seconds without engine output.
- Progress-log export at any time, including cleared, completed, failed, active, and waiting items.
- Completed rows provide **Launch video / Launch audio** and **Output folder** actions.
- Completed rows show the actual finalized file size, and that size survives queue recovery and appears in exported progress logs.
- Compact one-page layout verified at the minimum 1040×680 window size, with no settings-page scrollbar.
- Retry prioritization and working **Clear finished** during an active playlist.
- Per-format duplicate archives, so a prior MP3 does not block a new MP4 of the same source.
- Optional metadata, thumbnails, source sidecars, and audio chapter splitting.
- Tool downloads are verified against SHA-256 digests from GitHub release metadata.

## Quick start

1. Run either Windows edition. The first-run guide explains the whole workflow.
2. Choose **한국어** or **English** in the top-right menu.
3. Select **엔진 설치 시작 / Set up engine now** in the guide, or **설치 / Set up** in the Media engine card once.
4. Choose **영상 / Video** or **음원 / Audio only**.
5. Choose a file format and quality; the recommended defaults are MP4 1080p and MP3 256 kbps.
6. Paste a direct YouTube video or playlist URL and inspect it.
7. Add the result to the queue, then start the download.
8. Use Pause to stop safely after the current item, or save a progress log at any time.
9. After a successful download, launch the media or open its output folder directly from the completed row.

## Progress behavior

The queue dashboard reports exact entry counts such as **140 done / 32 remaining**. “Done” means an entry reached a terminal result; saved, already archived, failed, and cancelled outcomes remain separately visible.

Network retrieval shows percentage, speed, and ETA when provided by yt-dlp. FFmpeg post-processing does not always expose a trustworthy unified percentage through yt-dlp, so VoxVault shows the actual operation and an animated working bar. A 90-second silence warning is advisory: long 4K remuxes or transcodes can legitimately be quiet.

## Local data

- Settings, engine files, and queue checkpoint: `%LOCALAPPDATA%\VoxVaultMedia`
- Legacy fallback locations: `%LOCALAPPDATA%\VoxVaultMP3` and `%LOCALAPPDATA%\StoryVaultMP3`
- Media, optional sidecars, and per-format duplicate archives: the selected output folder

## Build from source

Requirements: Windows, .NET 8 SDK, and PowerShell.

```powershell
.\build.ps1 -Output .\artifacts
```

Run the built-in offline checks with:

```powershell
.\bin\Release\net8.0-windows\VoxVaultMedia.exe --self-test
```

The self-test covers URL/thumbnail allowlisting, playlist recognition and canonicalization, metadata/log injection resistance, all seven output formats, Unicode video/audio lookup, safe output launching, archive traversal rejection, queue reset/statistics, restart recovery, compiled XAML, and one-page layout at 1040×680 and 1240×780.

## Troubleshooting

- **Windows warns about the app:** builds are not Authenticode-signed; verify the file source before running.
- **Engine setup fails an integrity check:** do not bypass it. Retry later or check whether a proxy is modifying downloads.
- **Already archived:** duplicate history is separate for each media kind and format. Remove only the matching ID line if a deliberate repeat is required.
- **Working during conversion:** check the activity line. MP4/WebM conversion and WAV output can require substantial time and disk space.
- **Pause is not immediate:** pause takes effect safely between videos. Cancel is available when the active process must stop now.
- **The app/computer stopped:** reopen VoxVault and select the recovered-queue resume button.
- **Some videos failed:** export the progress log, prioritize failed items, update the engine, and retry.

See [ADVERSARIAL_REVIEW.md](ADVERSARIAL_REVIEW.md) for security and reliability findings.
