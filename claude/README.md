All commits by Claude only in this folder.

The one file outside it is `.github/workflows/claude-build.yml`: GitHub runs workflows only from `.github/workflows` at the top of the repository. It builds this folder and nothing else.

# Dash Cam Video Player

A Windows app for Qubo dashcam recordings. The camera writes a new clip every minute, in folders that do not sort by date. This app shows them as days and trips and plays them as one continuous recording.

## What it does

- Pick a day in a calendar and a time, and the video starts there.
- Clips play one after another by themselves. Nothing is merged or copied.
- Switch between the front and rear camera at the same moment of the drive.
- Watch both cameras together, side by side or one large and one small, with the sound of one of them or mute.
- Full screen with very few controls; the rest shows when the mouse moves.
- Emergency clips play in their place inside the drive.
- Save a trip, a day, a stretch of time or several days as one video file per camera.
- A footage report lists where the camera skipped frames.
- Delete from card: one window to delete old days, trips or pictures from the card, with a check step before anything goes.
- Playing and saving only read the card. Nothing is deleted except in the Delete from card window.

The full list is in [docs/FEATURES.md](docs/FEATURES.md).

## Download

Go to [Releases](https://github.com/krishnabhunia/dash_cam_video_player/releases) and download `DashCamVideoPlayer_<version>.zip`. Inside:

| Folder | File | Use it when |
|---|---|---|
| `portable/` | `DashCamVideoPlayer_<version>.exe` | You want one file to run, with nothing installed |
| `windows-x64/` | `DashCamVideoPlayer_<version>.exe` | You want it installed, with a Start menu entry and an uninstaller |

The files are not code-signed, so Windows SmartScreen may ask before the first run ("More info" → "Run anyway"). The portable file unpacks its video parts the first time it starts, so that start takes longer.

## Updates

The app checks this repository's Releases at every start. When a newer version exists, an **Update to vx.y.z** button appears at the top right.

Updating and downgrading share one window, **Update or downgrade**, opened from that button or from Settings:

| Part of the window | Shows |
|---|---|
| One list, newest first | new versions on top, the current version in its place (light yellow), old versions below |
| Two tags on every line | New, Current or Old, then Release or Beta |
| Filters | All, Release, Beta (for the whole list; the current version always stays) |
| What's changed | one button at the bottom left: opens the release notes of the selected line on GitHub |

A downgrade always asks first, saves a copy of the settings and pauses updates until **Resume updates** is pressed.

## Platforms

| Platform | State | Folder |
|---|---|---|
| Windows | Built and released | [windows/](windows/README.md) |
| macOS | Template only, not built yet | [macOS/](macOS/README.md) |
| Android | Template only, not built yet | [android/](android/README.md) |

[docs/PLATFORMS.md](docs/PLATFORMS.md) explains what is shared and what each platform adds.

## For developers

| Folder | What is in it |
|---|---|
| `common/src/DashCamVideoPlayer.Core` | Everything that needs no window: reading the card, days and trips, the player's rules, save plans, the footage report |
| `common/src/DashCamVideoPlayer.App` | The windows (C#, .NET 10, Avalonia 12), VLC for playing and FFmpeg for joining |
| `common/tests` | Unit tests for the Core |
| `common/scripts` | Versions, packaging and releases |
| `windows/`, `macOS/`, `android/` | What only one platform needs |
| `docs/` | Features, changes, releasing, platforms and third-party notices |

```
dotnet test common/tests/DashCamVideoPlayer.Core.Tests
dotnet run --project common/src/DashCamVideoPlayer.App
```

Versions and releases are automatic: see [docs/RELEASING.md](docs/RELEASING.md). Third-party parts are listed in [docs/THIRD-PARTY.md](docs/THIRD-PARTY.md).
