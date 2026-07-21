# VoxVault MP3

**A URL-driven YouTube video and playlist audio archive for Windows.**

VoxVault MP3 turns authorized YouTube videos into locally stored MP3 files. Paste a direct video or playlist URL, inspect it, add it to the queue, and let the app process entries one at a time. There is no keyword search, channel scraping, account system, advertising, or analytics.

> Download only videos you created or have permission to archive. VoxVault does not bypass DRM, private-video access, account permissions, or regional restrictions.

## Windows editions

- **Standalone:** one larger `VoxVaultMP3-Standalone.exe`; includes the .NET 8 desktop runtime and works on 64-bit Windows 10/11 without a separate runtime installation.
- **Lite:** one small `VoxVaultMP3-Lite.exe`; requires the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) on the computer.

Both editions have the same features. On first use, click **Set up** to install yt-dlp, FFmpeg, and Deno. Existing StoryVault MP3 settings and installed engine files are detected automatically.

## Highlights

- Direct YouTube video and playlist URLs.
- Automatic playlist expansion in published order, up to 1,000 entries.
- Sequential queue for unattended long-form archiving.
- Live queue dashboard with exact **done / remaining** counts, saved/archived/failed/cancelled/active/waiting breakdown, total entries, and known audio runtime remaining.
- Overall queue-processing bar that advances only when an entry reaches a terminal result; failures remain visibly separated from successful saves.
- **Prioritize failed** moves failed and cancelled rows to the front for the next run while preserving their original relative order.
- Safe **Pause queue / Resume queue** control. A pause waits for the current video to finish, then stops before the next item.
- Crash- and shutdown-resistant queue checkpoints. Interrupted work reopens as a recovered paused queue, and yt-dlp can reuse partial `.part` downloads.
- 128, 192, 256, or 320 kbps MP3 output.
- Metadata and thumbnail cover-art embedding.
- Optional chapter-track splitting.
- Optional source `.url` and `.info.json` sidecars.
- Retry, fragment retry, partial-download resume, and four concurrent media fragments.
- Duplicate protection using `.voxvault-archive.txt`; legacy `.storyvault-archive.txt` files remain supported.
- Honest progress reporting: measured download percentage, then an animated **Working…** state with the current FFmpeg operation.
- Activity heartbeat and a **Possibly stalled** warning after 90 seconds without engine output.
- **Clear finished** works while the playlist is still running and removes completed, failed, skipped, or cancelled rows without touching the active item.
- **Save progress log** exports a UTF-8 `.txt` session report at any time, including successful, failed, active, waiting, skipped, and cleared items.

## Quick start

1. Download either Windows edition from the latest GitHub release.
2. Run the executable.
3. Click **Set up** in the Media engine card. Downloads are fetched from project-owned GitHub releases and verified against the SHA-256 digest published in GitHub release metadata before execution.
4. Select an output folder and MP3 quality.
5. Paste a direct YouTube video or playlist URL and select **Inspect URL**.
6. Add the result to the queue and select **Download queue**.
7. Use **Save progress log** at any point for a partial or final conversion report.
8. Use **Pause queue** to stop safely between videos; **Resume queue** continues in order.
9. If some entries fail, select **Prioritize failed** before the next run to retry them first.

The default output folder for a fresh installation is `Music\VoxVault`.

## Progress behavior

The queue dashboard reports exact entry counts, for example **140 done / 32 remaining**. “Done” means an entry reached a terminal result, including a clearly itemized failure or cancellation; it does not imply every entry converted successfully. The overall bar measures queue processing, while each active row reports media progress.

Network retrieval displays a percentage, speed, and ETA when yt-dlp supplies them. yt-dlp does not expose a trustworthy live percentage from its FFmpeg child process, so conversion and final tagging deliberately use an indeterminate animated bar instead of a fake value. The queue row states the active operation and how recently the engine produced output. After 90 seconds of silence it reports **Possibly stalled** without automatically killing a potentially slow long-form conversion.

## Local data

- New settings and engine files: `%LOCALAPPDATA%\VoxVaultMP3`
- Legacy settings and engine files: `%LOCALAPPDATA%\StoryVaultMP3` (read automatically when the new location is empty)
- MP3s, source sidecars, and the duplicate archive: the output directory selected by the user
- Recoverable queue checkpoint: `%LOCALAPPDATA%\VoxVaultMP3\queue-session.json`

## Build from source

Requirements: Windows, .NET 8 SDK, and PowerShell.

```powershell
# Standalone single-file build
dotnet publish .\VoxVaultMP3.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o .\publish\standalone

# Lite single-file build
dotnet publish .\VoxVaultMP3.csproj -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=true -o .\publish\lite
```

The repository contains an automated `--self-test` mode covering URL validation, playlist recognition, duration formatting, and progress-label behavior.

## Troubleshooting

- **Setup fails an integrity check:** Do not bypass it. Retry later or verify that GitHub is accessible without a proxy modifying downloads.
- **Already archived:** Remove only the matching video-ID line from the archive file if a deliberate re-download is required.
- **Interrupted download:** Add the same URL again with the same output folder; `.part` data is normally resumed.
- **Working… during conversion:** This is expected. Check the activity line; if it reports **Possibly stalled**, inspect `ffmpeg.exe` CPU/disk activity before cancelling.
- **No chapter tracks:** Chapter splitting only applies when the creator supplied internal chapter metadata.
- **Items disappeared after Clear finished:** They are removed only from the visible queue and remain included in **Save progress log** for the rest of the application session.
- **Computer or app stopped mid-queue:** Reopen VoxVault. The saved queue is recovered in a paused state; select **Resume saved queue**. Any active item is safely returned to waiting and may reuse yt-dlp partial data.
- **Pause does not stop the current video immediately:** This is intentional. Terminating yt-dlp or FFmpeg mid-write can leave avoidable cleanup work, so pause takes effect between items. Use **Cancel** only when the active process must be stopped.
- **Overall bar reached 100% but failures are listed:** The bar measures entries processed, not successful conversions. Check the saved/failed breakdown, use **Save progress log**, then select **Prioritize failed** to put retryable rows first.

See [ADVERSARIAL_REVIEW.md](ADVERSARIAL_REVIEW.md) for the release threat review and residual risks.
