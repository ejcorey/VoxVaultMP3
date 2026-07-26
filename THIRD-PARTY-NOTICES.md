# Third-party components

VoxVault Media downloads these components on the user's explicit **Set up** or **Update** action. New installations use `%LOCALAPPDATA%\VoxVaultMedia\Tools`; existing VoxVault MP3 and StoryVault engine files are reused when present. Components remain governed by their own licenses.

- **yt-dlp** — https://github.com/yt-dlp/yt-dlp — The Unlicense for yt-dlp code; official executable distributions include third-party components under their respective licenses.
- **FFmpeg builds for yt-dlp** — https://github.com/yt-dlp/FFmpeg-Builds — FFmpeg and included libraries are governed by the licenses described by that project/build.
- **Deno** — https://github.com/denoland/deno — MIT License.

The app intentionally downloads release artifacts over HTTPS from those project-owned GitHub repositories. Review each project's current release notices for complete license texts and source-offer details.
