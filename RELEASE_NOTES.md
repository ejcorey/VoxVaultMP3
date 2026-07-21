# VoxVault MP3 1.3.0

- Renamed StoryVault MP3 to VoxVault MP3.
- Added automatic migration for existing settings and media-engine files.
- Preserved legacy duplicate archives while using `.voxvault-archive.txt` for new folders.
- Added SHA-256 verification for yt-dlp, Deno, and FFmpeg release downloads.
- Added a 1,000-entry playlist safety limit.
- Fixed **Clear finished** during active playlist downloads.
- Added on-demand partial/final UTF-8 conversion reports through **Save progress log**.
- Added safe **Pause queue / Resume queue** behavior between videos.
- Added atomic queue checkpoints so paused or interrupted playlists survive application exits, Windows shutdowns, and unexpected restarts.
- Added an original brass-and-iron VoxVault Windows icon and embedded it in both editions.
- Retained ordered video/playlist URL queueing, readable light UI, and honest conversion activity reporting from 1.1.
- Published Standalone and Lite Windows x64 editions.
