# macOS

Template only: nothing here is built or tested yet. The Windows app's code in `common/` already runs on macOS in principle (Avalonia and VLC both do), so the macOS version is mostly packaging.

## What to add

| SrNo. | Step | Detail |
|---|---|---|
| 1 | VLC for macOS | Add the `VideoLAN.LibVLC.Mac` package to `DashCamVideoPlayer.App.csproj`, for the `osx-arm64` and `osx-x64` runtimes |
| 2 | FFmpeg | Put an `ffmpeg` binary next to the app's program inside the bundle; `FfmpegLocator` already looks there |
| 3 | Publish | `dotnet publish common/src/DashCamVideoPlayer.App -c Release -r osx-arm64` (and `osx-x64` for Intel Macs) |
| 4 | App bundle | Copy the published files into `Dash Cam Video Player.app/Contents/MacOS`, with `Info.plist` from this folder in `Contents` and an `.icns` icon in `Contents/Resources` |
| 5 | Disk image | `hdiutil create` a `.dmg` from the bundle, named `DashCamVideoPlayer_<version>.dmg` |
| 6 | Pipeline | Add a `macos-latest` job to `.github/workflows/claude-build.yml` and pass the `.dmg` to `release.py package --dmg`; the ZIP already has the `macOS/` folder |
| 7 | Finding the card | Make `CardScanner.Detect` also look for `/Volumes/*/QUBO` |
| 8 | Updates | Teach `UpdateService` to replace the app bundle instead of the `.exe` |
| 9 | Signing | Without an Apple Developer ID the app is unsigned, and macOS asks before the first run |

## Files here

| File | What it is |
|---|---|
| `Info.plist` | The app bundle's description, ready to use. `__VERSION__` is replaced by the pipeline. |
