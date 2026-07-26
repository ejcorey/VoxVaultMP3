# Adversarial review — VoxVault Media 2.2.2

This review treats URLs, remote release assets, playlist metadata, filenames, subprocess output, and local state as untrusted inputs.

## Scope and method

The review covered the complete application and release path: URL parsing, playlist expansion, remote metadata, thumbnail retrieval, queue accounting, pause/cancel/restart state transitions, local JSON migration, output naming and launch, conversion logs, yt-dlp/FFmpeg/Deno process construction, engine download and extraction, bilingual UI state, build configuration, direct EXEs, ZIPs, checksums, and GitHub publishing. Trust boundaries were checked for injection, path traversal, arbitrary process execution, unsafe shell argument construction, credential-bearing or non-HTTPS URLs, memory/disk exhaustion, archive bombs, stale or partial state, race-prone UI actions, Unicode loss, misleading progress, and supply-chain substitution.

The repository has no NuGet package dependencies beyond the .NET 8 Windows framework. Review included a normal warning-free Release build, the full .NET `latest-all` analyzer set, explicit searches for process/file/network/deserialization entry points, malicious-fixture tests, and independent execution of both published packages. Analyzer suggestions that conflict with WPF's required UI synchronization context or concern public-API naming rather than security were reviewed but not mechanically applied.

## 2.2.2 follow-up findings fixed

- Empty or unsafe `v`/`list` values previously passed the URL shape check, and an empty `list=` could route a valid watch URL through playlist inspection. Query identifiers now require the same bounded YouTube-safe character set as recovered video IDs.
- Inspection, engine update, and queue start had separate button guards that could race when one asynchronous operation changed control state. A shared operation gate now serializes every process that reads or replaces the media engine.
- A persisted resume flag was trusted even when no queued work survived restoration. Resume state is now conditional on an actual waiting item and clears when the last recovered item is removed.
- Closing immediately after **Cancel** could save the run as resumable before the cancellation handler updated every row. Shutdown persistence now distinguishes user cancellation from ordinary app/Windows shutdown.

## Findings fixed before release

### High — playlist metadata could redirect a queued item away from YouTube

Flat playlist JSON included `webpage_url`/`url` fields that were previously accepted whenever syntactically absolute. A compromised extractor response could therefore turn an inspected YouTube playlist into a later download from another host. Every accepted entry now requires a strict video-ID character/length check and is rebuilt as a canonical `https://www.youtube.com/watch?v=ID` URL. Duplicate IDs are removed before the preview is created. The downloader independently repeats URL and ID validation and again constructs the canonical URL instead of trusting checkpoint or preview text.

### High — engine packages had integrity checks but no resource or extraction ceilings

SHA-256 prevented accidental corruption but did not stop an upstream-controlled release from declaring an enormous asset or archive. Engine metadata is now capped at 4 MiB; each compressed asset is capped at 1 GiB and must exactly match GitHub's declared size; extraction is capped at 4 GiB and 50,000 entries. Archive entries are preflighted before extraction to reject traversal outside the staging directory, Unix symlinks, extreme compression ratios, integer overflow, and ambiguous duplicate executable matches. Redirects are limited to HTTPS GitHub release/CDN hosts, while digest comparison remains constant-time.

### High — restored media paths were extension-bound but not source-bound

A locally tampered checkpoint could point a completed row at an unrelated `.mp4` or `.mp3`. Launch candidates must now have a fully qualified supported path, exclude Windows device namespaces and alternate-data-stream syntax, and end in the exact immutable `[YouTube ID]` suffix. Unicode path repair uses the same rule and searches only the selected top-level directory and expected extension. Folder opening no longer builds an Explorer argument string; Windows receives the directory as the shell target directly.

### Medium — thumbnail metadata accepted arbitrary absolute URIs

Direct `BitmapImage` loading of arbitrary schemes could read a local path or contact an attacker-controlled network location. Thumbnail URLs now require HTTPS, default ports, no embedded credentials, a 2,048-character ceiling, and an approved YouTube/Google image host suffix checked on label boundaries. Restored thumbnails pass the same validation, and decode width is bounded for the small preview surface.

### Medium — remote metadata could forge UI or progress-log lines

Titles, creators, error text, and checkpoint fields could include newlines and control characters, allowing a text log to appear to contain forged success/failure records or making the UI difficult to review. Remote fields are now collapsed to a single line, length-bounded at ingress, and sanitized again when a log is written. Durations, chapters, timestamps, URLs, and IDs are independently bounded or canonicalized.

### Medium — subprocess output and plugin discovery expanded the attack surface

Inspection previously accumulated stdout/stderr without a hard ceiling, and yt-dlp could discover user plugin directories despite ignoring configuration. Inspection output is now drained with bounded retention (32 MiB stdout, 2 MiB stderr), remembered download errors are capped, individual progress lines are bounded before parsing, network sockets have a 30-second timeout, external plugin directories are disabled, and both stdout/stderr remain asynchronously drained to avoid pipe deadlocks. The installed yt-dlp 2026.07.04 build was explicitly checked for compatibility with the hardened options.

### Medium — session history could grow past the recovery contract

Individual playlists were capped, but repeatedly adding playlists could grow the in-memory session beyond the 5,000-item restore ceiling and produce a checkpoint that could not be faithfully recovered. Add-to-queue now enforces the same 5,000-item limit used by persistence, reports the limit in both languages, and keeps hidden terminal rows in duplicate accounting until explicitly reset.

### Medium — repeated Enter presses could overlap URL inspections

The URL textbox remained active while the Inspect button was disabled, so Enter could start another inspection, cancel or race UI state, and allow an earlier `finally` block to re-enable controls during later work. A dedicated inspection guard now serializes inspection requests. Cancellation-token sources for inspection, download, and engine setup are disposed deterministically.

### Low — completed statistics had no explicit lifecycle reset

**Clear finished** intentionally hid rows without deleting them from partial logs and overall totals, but there was no separate control to start fresh accounting. **Reset totals** now removes only terminal session records and finished visible rows, preserves waiting work, downloaded media, and duplicate archives, is unavailable during active processing, requires a default-No confirmation, checkpoints immediately, and is fully localized. The operation is tested independently from the confirmation UI.

### Low — typed output folders could bypass Browse-time path quality

The folder textbox could contain a relative or device-namespace path even though Browse returned a normal absolute path. Download start and folder opening now require a bounded, fully qualified, normalized path and reject Windows device namespaces. Converter arguments continue to use `ArgumentList` rather than a command shell.

### High — Unicode console output made valid downloaded files impossible to launch

yt-dlp successfully created Korean-titled media files, but the path returned through redirected console output could lose Korean and Windows-safe Unicode replacement characters. The queue then stored a plausible but nonexistent ASCII-only path, so **Launch video** incorrectly reported that the file was missing. Successful downloads now resolve the real top-level output by the template's immutable `[YouTube ID]` suffix and expected allowlisted extension. Old affected rows use the same repair path lazily, and the queue checkpoint is corrected after resolution. The resolver does not search arbitrary executables or recursively traverse unrelated directories.

Regression tests now create real Korean/special-character MP4 and MP3 files, supply deliberately damaged reported paths, require resolution to the exact existing file, and reject a mismatched video ID.

### Medium — a tampered checkpoint could turn “Launch video” into arbitrary file execution

Queue checkpoints are local user-writable JSON, so an output path cannot be trusted merely because a row says it completed. Launch controls now appear only for successful rows whose output extension is one of the seven supported media formats. The click handler repeats that allowlist check, verifies the file still exists, and relies on the user's explicit click before asking Windows to open it.
Relative paths, unsupported extensions, oversized paths, and invalid paths are rejected. Restored output paths are sanitized before they reach the UI.

### Low — first-run setup was discoverable only through an engine card below the fold

New users could paste a URL before understanding that the media engine must be installed. A localized first-run overlay now explains the three-step workflow and can initiate engine setup directly. Dismissing it is persisted, while a permanent help button keeps the guide recoverable.

### Low — the settings scrollbar concealed required controls

Large default padding forced the engine card and legal notice below the visible page at ordinary desktop sizes. Spacing, controls, preview media, and queue rows were compacted without reducing text contrast. Automated WPF layout checks verify that the complete settings surface has no vertical overflow at both 1040×680 and 1240×780.

### Informational — a portable executable has no reliable installer timestamp

Standalone and Lite builds can be copied without an installer, so filesystem creation dates are not a stable installation record. The About section stores an immutable first-opened timestamp in the app settings instead and labels it accurately. For users upgrading from older settings, the first 2.1 launch becomes the recorded timestamp.

### Medium — local state files could be used for memory or UI denial of service

The app intentionally trusts no executable content from settings or queue checkpoints, but a same-user attacker could still create huge strings or implausible timestamps. Settings are now rejected above 1 MiB, output folders must be fully qualified, and first-open timestamps outside a plausible range are reset. Restored URLs, thumbnails, titles, creators, details, health messages, and output paths are length-bounded. Settings writes now use a same-directory temporary file followed by replacement so a shutdown is less likely to leave truncated JSON.

### High — a legacy MP3 archive could incorrectly block video output

Using one download archive for every output type would mark a source as complete after an MP3 conversion and silently skip a later MP4 request. Duplicate history is now separated by media kind and normalized output format. Legacy archives are consulted only for MP3, preserving old protection without blocking new video or audio formats.

### Medium — tampered settings could become arbitrary converter arguments

The settings JSON is user-writable and cannot be trusted as a valid format profile. Output formats and quality values now pass strict allowlists before they become yt-dlp arguments. An invalid video format falls back to MP4; an invalid audio format falls back to MP3. Process arguments continue to use `ArgumentList`, so values are never interpreted by a shell.

### Medium — MP4 compatibility and preservation goals conflict

The best YouTube stream may use a codec that common MP4 players do not support. MP4 mode now prefers MP4/M4A streams and broadly compatible H.264/AAC ordering, then uses FFmpeg conversion only when needed. MKV is offered as the preservation-oriented alternative; the UI and documentation disclose that MP4/WebM conversion can be slow.

### Medium — mode switching could corrupt a long queue's output profile

Changing media type or format while a playlist was running could create mixed, surprising output. Language, media type, format, quality, output folder, and processing options are locked for the active run. Settings are saved before queue execution and survive shutdown recovery.

### Low — WAV received meaningless lossy-quality and artwork options

WAV does not use the lossy bitrate selector, and embedded thumbnail behavior is not consistent across players. WAV mode disables the quality and cover-art controls and omits those yt-dlp postprocessor arguments.

### Low — bilingual UI could leave technical states untranslated

Static labels alone were insufficient for a beginner-facing localized workflow. URL errors, engine setup, playlist preview, queue states, progress operations, heartbeat warnings, restart recovery, dialogs, and exported logs now use the selected language. The application defaults to Korean and uses a Korean-capable Windows font fallback.

### High — downloaded executables were not cryptographically verified

The setup flow previously trusted HTTPS and stable `latest/download` links alone. A compromised release asset, repository, proxy, or redirect could result in an altered executable being installed. Setup now resolves each asset through the GitHub Releases API, requires a `sha256:` digest in GitHub's release metadata, computes SHA-256 locally, and compares the bytes in constant time before extraction or activation. Missing or mismatched digests stop setup.

### Medium — rename could discard settings, engine state, and duplicate history

Changing the product data directory and archive filename naively would force a large engine reinstall and could re-download previously archived videos. VoxVault checks its new settings/tool location first, falls back to the legacy StoryVault location, and recognizes legacy `.storyvault-archive.txt` files when a new archive does not exist.
The 1.x settings schema is detected explicitly and migrated to Audio/MP3 so a recovered legacy queue cannot silently change into video downloads.

### Medium — unbounded playlists could exhaust UI resources

Playlist metadata was accepted without a size ceiling and rendered through a desktop queue. A malicious or accidental enormous playlist could consume significant memory and make the interface unresponsive. Inspection now rejects playlists above 1,000 entries with a clear message.

### Medium — post-processing looked frozen and implied false precision

FFmpeg progress is captured internally by yt-dlp and does not expose a trustworthy live percentage to this application. Holding a determinate bar at 96% falsely implied measurement and looked stalled. Conversion and finalization now use an animated indeterminate state, operation text, last-output heartbeat, and a 90-second silence warning.

### Low — mixed inherited colors made content unreadable

WPF native controls did not consistently inherit the original dark foreground palette, producing black-on-dark and white-on-white states. The interface now uses explicit high-contrast light surfaces and foreground colors, including dropdown and disabled states.

### Low — playlist URLs embedded in watch links were treated as single videos

`watch?v=...&list=...` links are now recognized as playlists, expanded in order, de-duplicated by video ID, and downloaded one entry at a time.

### Low — finished rows could not be cleared during a running playlist

The control was disabled for the entire download loop and its enabled state was only refreshed after the loop ended. It now remains available whenever a finished row exists, refreshes after each item, and never removes the active row. Cleared rows are retained in a separate session history so reporting remains complete.

### Low — partial outcomes had no durable user-readable report

The queue was the only view of outcomes, making a 160-item partial run difficult to audit. **Save progress log** now writes a UTF-8 text report at any time with counts and per-item details for successes, failures, skipped duplicates, cancellations, active work, and waiting entries. Session history survives use of **Clear finished**.

### Medium — queue state was lost on application or computer shutdown

An unattended playlist had no durable queue checkpoint, so a restart required re-inspection and manual reconstruction. VoxVault now writes an atomic, write-through JSON checkpoint before each item and after every terminal result, queue edit, pause, resume, or cancel action. A previously active item is normalized back to waiting on startup, the entire visible order is restored, and the recovered queue requires an explicit resume. Writes use a temporary file followed by atomic replacement to avoid accepting a half-written checkpoint.

### Low — unsafe mid-process pause could corrupt transient output

Suspending or killing yt-dlp/FFmpeg at an arbitrary instruction boundary can leave handles and post-processing state in an uncertain condition. **Pause queue** therefore becomes effective at the next item boundary. The interface states that the active item is finishing, while **Cancel** remains available for users who intentionally need an immediate stop.

### Medium — queue totals could become misleading after rows were cleared

Counting only visible rows would make a playlist appear to shrink whenever **Clear finished** was used. The dashboard now derives totals from the durable session history, including cleared results, while the queue badge continues to represent visible rows. “Done” is explicitly defined as terminally processed rather than successfully converted; saved, archived, failed, and cancelled outcomes are displayed separately so a 100% processing bar cannot conceal failures.

### Low — retry prioritization order was not represented in restart checkpoints

Earlier checkpoints recorded whether an item was visible but reconstructed visible rows in original session-add order. A bulk retry-prioritization feature would therefore silently lose its order after shutdown. Checkpoints now store a bounded numeric visible-order field, restore old checkpoints with session order as a fallback, and sort only the already capped set of restored entries.

### Low — bulk retry controls could mutate an active queue

Reordering entries while the download loop holds its own pending snapshot would create a mismatch between the displayed order and actual execution order. **Prioritize failed** is disabled throughout an active run and only resets and reorders failed/cancelled rows while idle. The new order is checkpointed immediately.

## Existing defenses reviewed

- URL validation accepts only explicit YouTube hostnames, rejects credentials/custom ports, and upgrades HTTP input to HTTPS before the extractor sees it.
- Process arguments use `ProcessStartInfo.ArgumentList`, preventing shell interpretation of URLs, titles, paths, and metadata.
- yt-dlp is invoked with `--ignore-config` and `--no-plugin-dirs`, preventing unrelated user configuration or plugins from silently changing app behavior.
- Playlists are flattened during inspection and each queued URL is later downloaded with `--no-playlist`, preventing recursive or accidental bulk expansion.
- Output filenames are bounded and Windows-sanitized by yt-dlp.
- Tool staging uses a per-install GUID directory under the app's fixed data directory and is removed after success or failure.
- Downloads remain sequential, limiting network, CPU, and disk amplification.
- Queue sessions/checkpoints share a 5,000-item ceiling; malformed or oversized files are ignored; recovered IDs, timestamps, thumbnails, text, and URLs are revalidated.
- Restored output actions require a fully qualified supported-media path with the expected `[YouTube ID]` suffix; device namespaces and alternate data streams are rejected.
- Queue-count calculations are linear over the capped session history and do not inspect the filesystem or contact the network.
- Video/audio format and quality choices are allowlisted again in the downloader, independent of UI validation.
- Duplicate archives are isolated by normalized media kind and format.
- WAV skips irrelevant bitrate and cover-art postprocessors; chapter splitting is audio-only.
- Video thumbnail artwork is saved beside video instead of being forced into containers with inconsistent support.
- Engine assets require approved HTTPS redirect hosts, exact declared byte counts, SHA-256 equality, and bounded preflighted extraction.
- URL inspection output, error retention, remote text fields, and release metadata all have explicit memory ceilings.
- Resetting totals never edits downloaded media or per-format duplicate archives and cannot run concurrently with conversion.

## Residual risks

- The application and release executables are not Authenticode-signed, so Windows SmartScreen may warn until reputation is established.
- GitHub account or upstream project compromise remains a supply-chain risk because asset digests and assets share the same release authority. Digest verification protects against corruption and mismatched delivery, not a malicious upstream release.
- Installed engine executables are verified during download but are not continuously re-hashed on every launch. Malware already running as the same Windows user could replace local tools, settings, or the app itself.
- Activating four engine executables is not a cross-file atomic transaction. Power loss during the brief copy phase could leave a mixed tool set; the next update is the recovery path.
- YouTube can change extraction behavior without notice. Engine updates may be required.
- Long conversions can legitimately produce little output. The 90-second warning is advisory and does not prove a deadlock.
- Public videos may still be copyrighted. The user remains responsible for authorization and platform terms.
- Queue checkpoints contain source URLs, titles, status, and output paths in the current Windows user's local application-data directory. They are not encrypted at rest.
- A “Best available” or 4K download can consume large disk space; this release does not perform a reliable preflight size reservation because source sizes are not always known.
- Forced MP4 or WebM conversion can be CPU-intensive and may increase generation loss. MKV is the safer preservation choice when broad playback compatibility is not required.
- Language selection is persisted globally, not stored separately for each queue item; detail text already written to an older checkpoint may remain in its original language.
- Output media is not malware-scanned by the app. Sidecar metadata and thumbnails originate from the remote source and should be treated as untrusted files.
- Launching media delegates to the user's Windows file association. A compromised media player or malicious-but-valid media file remains outside the app's protection boundary.
- HTTPS thumbnail hosts and GitHub CDNs still learn the user's IP address when those resources are requested. VoxVault has no proxy/anonymity layer.
- The app does not inspect available disk space before a media download because YouTube does not always provide a reliable final size, especially when streams must be merged or transcoded.

## Validation performed

- Release build: zero compiler warnings and errors.
- Full .NET `latest-all` analyzer pass reviewed; no cryptography, SQL, native-code, or insecure-deserialization diagnostic was reported. WPF synchronization-context and public-API style advisories were assessed separately.
- Dependency inventory confirmed zero third-party NuGet packages.
- Built-in URL, HTTPS upgrade, credential/custom-port rejection, strict video-ID, safe-thumbnail, remote-text normalization, playlist, duration, bilingual progress/log, exact queue-statistics, reset semantics, reordered queue-restore, and partial-log tests.
- Argument-profile tests for MP4, MKV, WebM, MP3, M4A, Opus, and WAV, including invalid-setting fallback.
- Installed yt-dlp 2026.07.04 accepted `--ignore-config`, `--no-plugin-dirs`, and the socket-timeout option used by this release.
- Output action tests cover video/audio labels, supported-extension allowlisting, and executable-path rejection.
- Real-filesystem regression tests resolve deliberately corrupted paths to exact Korean/special-character MP4 and MP3 files by video ID, and reject mismatched IDs.
- Malicious archive tests reject `../` traversal before any escaped file is written; safe nested extraction and approved/hostile GitHub host cases are also covered.
- Hardened output tests reject relative paths, unrelated existing media, device/ADS syntax, and mismatched IDs; restored checkpoint fields are bounded and settings are size-limited.
- Compiled WPF layout tests assert that the settings panel fits without scrolling at 1040×680 and 1240×780.
- Both published Windows packages pass the full offline self-test independently; SHA-256 checksums and version metadata are generated after the final publish.
