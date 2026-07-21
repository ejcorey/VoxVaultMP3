# Adversarial review — VoxVault MP3 1.4.0

This review treats URLs, remote release assets, playlist metadata, filenames, subprocess output, and local state as untrusted inputs.

## Findings fixed before release

### High — downloaded executables were not cryptographically verified

The setup flow previously trusted HTTPS and stable `latest/download` links alone. A compromised release asset, repository, proxy, or redirect could result in an altered executable being installed. Setup now resolves each asset through the GitHub Releases API, requires a `sha256:` digest in GitHub's release metadata, computes SHA-256 locally, and compares the bytes in constant time before extraction or activation. Missing or mismatched digests stop setup.

### Medium — rename could discard settings, engine state, and duplicate history

Changing the product data directory and archive filename naively would force a large engine reinstall and could re-download previously archived videos. VoxVault checks its new settings/tool location first, falls back to the legacy StoryVault location, and recognizes legacy `.storyvault-archive.txt` files when a new archive does not exist.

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

- URL validation accepts only explicit YouTube hostnames and HTTP(S), limiting arbitrary extractor input and SSRF-style host substitution.
- Process arguments use `ProcessStartInfo.ArgumentList`, preventing shell interpretation of URLs, titles, paths, and metadata.
- yt-dlp is invoked with `--ignore-config`, preventing unrelated user configuration from silently changing app behavior.
- Playlists are flattened during inspection and each queued URL is later downloaded with `--no-playlist`, preventing recursive or accidental bulk expansion.
- Output filenames are bounded and Windows-sanitized by yt-dlp.
- Tool staging uses a per-install GUID directory under the app's fixed data directory and is removed after success or failure.
- Downloads remain sequential, limiting network, CPU, and disk amplification.
- Queue checkpoints are capped during restore, malformed or oversized files are ignored, and restored entries must still pass the YouTube URL allowlist.
- Queue-count calculations are linear over the capped session history and do not inspect the filesystem or contact the network.

## Residual risks

- The application and release executables are not Authenticode-signed, so Windows SmartScreen may warn until reputation is established.
- GitHub account or upstream project compromise remains a supply-chain risk because asset digests and assets share the same release authority. Digest verification protects against corruption and mismatched delivery, not a malicious upstream release.
- YouTube can change extraction behavior without notice. Engine updates may be required.
- Long conversions can legitimately produce little output. The 90-second warning is advisory and does not prove a deadlock.
- Public videos may still be copyrighted. The user remains responsible for authorization and platform terms.
- Queue checkpoints contain source URLs, titles, status, and output paths in the current Windows user's local application-data directory. They are not encrypted at rest.

## Validation performed

- Release build: zero compiler warnings and errors.
- Built-in URL, playlist, duration, progress-label, exact queue-statistics, reordered queue-restore, and partial-log self-test.
- Live parsing of a 166-entry YouTube playlist, with UI queue count verified at 166.
- End-to-end Creative Commons MP3 conversion with metadata and cover art.
- Duplicate-archive behavior.
- Standalone and framework-dependent Lite package startup tests.
- Visual render inspection at high DPI.
