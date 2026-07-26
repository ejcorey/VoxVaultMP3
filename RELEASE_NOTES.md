# VoxVault Media 2.2.2

- Rejected empty, whitespace-only, malformed, and path-like YouTube `v`/`list` query values before launching yt-dlp; an empty `list=` no longer misclassifies an otherwise valid video URL as a playlist.
- Prevented engine installation/update, URL inspection, and queue download from starting over one another and racing the same yt-dlp/FFmpeg/Deno files.
- Fixed recovered queues that incorrectly remained marked “resume required” after every waiting item had already finished or been removed.
- Fixed a cancel-then-shutdown race that could resurrect a queue the user had explicitly stopped.
- Added regression coverage for malformed URL parameters, media-engine operation locking, completed-only recovery checkpoints, and cancellation-aware shutdown persistence.

## 2.2.1

- Completed video and audio rows now show the actual final file size directly beneath the 100% progress label.
- File sizes are read from the finalized media file, saved in restart checkpoints, refreshed when a damaged Unicode path is repaired, and included in bilingual conversion logs.
- Existing local completed items recover their current size on restart; restored network paths are not probed automatically.
- Added regression coverage for byte formatting, zero-byte media, filesystem reads, checkpoint persistence, log output, WPF bindings, and both packaged EXEs.

## 2.2.0

- Added **집계 초기화 / Reset totals** beside the overall queue progress. It clears terminal session totals and finished rows after confirmation while preserving waiting items, downloaded files, and duplicate-protection archives.
- The reset remains available after **Clear finished**, survives localization changes, is disabled during active work, and is persisted immediately.
- Canonicalized every inspected and downloaded playlist entry back to an HTTPS YouTube watch URL and rejected malformed video IDs, credentials, custom ports, and non-YouTube metadata URLs.
- Restricted thumbnails to approved HTTPS YouTube/Google image hosts and sanitized remote titles, creators, errors, and log fields to one line with strict length bounds.
- Hardened completed-file launch against checkpoint tampering, device paths, alternate data streams, unrelated media paths, and Unicode console-path damage by requiring the expected `[YouTube ID]` suffix.
- Disabled external yt-dlp plugin directories, bounded inspection/error output, added socket timeouts, and capped session history at 5,000 entries.
- Hardened engine setup with approved redirect hosts, exact release size checks, 1 GiB download limits, 4 GiB/50,000-entry extraction limits, zip-slip and symlink rejection, unique executable discovery, bounded release metadata, and tool-version timeouts.
- Expanded offline regression coverage for reset behavior, URL canonicalization, metadata/log injection, thumbnail allowlisting, Unicode video/audio lookup, mismatched media IDs, archive traversal, download-host allowlisting, XAML wiring, and compact layout.

## 2.1.1

- Fixed **Launch video / Launch audio** for Korean and other Unicode filenames. The app now resolves the actual file by its immutable YouTube video ID instead of trusting a console-rendered filename.
- Existing completed queue rows with a damaged saved filename repair themselves when **Launch** or **Output folder** is clicked; no redownload is required.
- Added real-filesystem regression coverage for Korean/special-character MP4 and MP3 output paths.

## 2.1.0

- Added **Launch video / Launch audio** to every successfully completed queue row.
- Added a per-item **Output folder** button.
- Added a Korean/English first-run guide covering engine setup, save settings, URL inspection, and queue start.
- Added a permanent **Quick guide** header button so the walkthrough can be reopened.
- Added an About section with author **U Bin Kim / 김유빈**, version number, app-data location, and the first-opened timestamp for that computer.
- Compacted the complete interface into one page without a settings scrollbar, verified down to 1040×680.
- Restricted launch actions to the seven supported media extensions and handles missing/moved files safely.
- Hardened local settings and recovered checkpoints with size, length, timestamp, full-path, and extension validation plus safer settings-file replacement.

## 2.0 foundation

- Expanded the app from MP3-only output to Video and Audio modes.
- Added MP4, MKV, WebM, MP3, M4A, Opus, and WAV output.
- Added practical video-resolution and audio-quality presets with beginner-friendly descriptions.
- Added a Korean-first UI and live Korean/English switching.
- Changed duplicate tracking to separate media-kind/format archives, while retaining legacy MP3 history.
- Preserved ordered playlists, honest progress, activity/stall messaging, pause/recovery, partial logs, retry prioritization, and Clear finished.
- Renamed Windows binaries to `VoxVaultMedia-Standalone.exe` and `VoxVaultMedia-Lite.exe`.
- Migrates prior VoxVault MP3 and StoryVault settings and engine installations.

## Compatibility note

MP4 prefers widely compatible streams and may invoke FFmpeg conversion when the source codecs do not fit MP4. MKV usually avoids unnecessary transcoding. WebM and WAV can be significantly larger or slower depending on the source.
