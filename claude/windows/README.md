# Windows

The app itself is shared code in `common/src/DashCamVideoPlayer.App`. This folder holds what only Windows needs.

| File | What it is |
|---|---|
| `installer/DashCamVideoPlayer.iss` | Inno Setup script for the set-up program. Installs for the current user (no administrator rights), adds a Start menu entry and an uninstaller. |
| `ffmpeg/ffmpeg.exe` | Not in the repository. The pipeline downloads it here before building, and the build packs it into the app. For a local build, put any recent `ffmpeg.exe` here, or have FFmpeg on your PATH. |

The pipeline builds both Windows packages: the portable single file and the set-up program.

| Package | How VLC and FFmpeg travel |
|---|---|
| Portable `.exe` | Inside the one file. They are unpacked to a temporary folder the first time each version starts. |
| Set-up `.exe` | The set-up program installs that same single file. |
