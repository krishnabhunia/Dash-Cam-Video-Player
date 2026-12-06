# One app, three platforms

The repository is laid out so Windows, macOS and Android share as much as possible. Windows is built today. macOS and Android have templates that say exactly what to add.

## What is shared

| Part | Folder | Shared by |
|---|---|---|
| Reading the card, days, trips, emergency clips | `common/src/DashCamVideoPlayer.Core` | Windows, macOS, Android |
| The player's rules (next clip, camera switch, go to time) | `common/src/DashCamVideoPlayer.Core` (`PlayerController`) | Windows, macOS, Android |
| Save plans, chapters, footage report | `common/src/DashCamVideoPlayer.Core` | Windows, macOS, Android |
| Versions, update and downgrade lists | `common/src/DashCamVideoPlayer.Core` | Windows, macOS, Android |
| The windows | `common/src/DashCamVideoPlayer.App` (Avalonia) | Windows, macOS; Android reuses the views in a phone layout |
| Playing with VLC (`VlcEngine`) | `common/src/DashCamVideoPlayer.App` | Windows, macOS, Android: VLC hands over plain pixels, so no platform window is needed |
| Unit tests | `common/tests` | All |
| Version numbers, ZIP layout, releases | `common/scripts/release.py`, `.github/workflows/claude-build.yml` | All: one workflow, one ZIP |

## What each platform adds

| Need | Windows | macOS | Android |
|---|---|---|---|
| VLC itself | `VideoLAN.LibVLC.Windows` package | `VideoLAN.LibVLC.Mac` package | `VideoLAN.LibVLC.Android` package |
| FFmpeg for saving | `ffmpeg.exe`, downloaded by the pipeline | An `ffmpeg` binary inside the app bundle | No command-line FFmpeg: needs an FFmpeg library, or saving is left out at first |
| Package | Portable `.exe` and set-up `.exe` | `.app` in a `.dmg` | `.apk` |
| Finding the card | A QUBO folder on any drive | A QUBO folder under `/Volumes` | A folder the user picks through Android's file picker (card reader or copied folder) |
| In-app update | Yes | Yes (replace the app bundle) | No: your rule is that Android APKs do not update themselves |
| Place in the release ZIP | `portable/`, `windows-x64/` | `macOS/` | `Android/` |

## Order of work

| SrNo. | Step | State |
|---|---|---|
| 1 | Windows app | Done in 1.0.0 |
| 2 | macOS build | Template in `macOS/` |
| 3 | Android app | Template in `android/` |
