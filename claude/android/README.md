# Android

Template only: nothing here is built or tested yet. An Android app would share `common/src/DashCamVideoPlayer.Core` unchanged, and reuse the player's rules and the VLC engine.

## What to add

| SrNo. | Step | Detail |
|---|---|---|
| 1 | Android project | An Avalonia Android project here (`android/DashCamVideoPlayer.Android`), target `net10.0-android`, that references `DashCamVideoPlayer.Core` |
| 2 | VLC for Android | The `VideoLAN.LibVLC.Android` package; `VlcEngine` hands over plain pixels, so it needs no Android video view |
| 3 | Phone layout | One column: calendar and trips on one screen, the video with its timeline on the next. The desktop window's two panes do not fit a phone. |
| 4 | Finding the recordings | Android's folder picker (Storage Access Framework). The card sits in a USB card reader, or the QUBO folder is copied to the phone. `CardScanner` needs a variant that reads through that picker instead of plain paths. |
| 5 | Saving as one file | There is no command-line FFmpeg on Android. Either add an FFmpeg library, or leave saving out of the first Android version. |
| 6 | Package | `dotnet publish -f net10.0-android -c Release` gives a signed `.apk`, named `DashCamVideoPlayer_<version>.apk`. It needs a signing key kept in the repository's secrets. |
| 7 | Pipeline | Add the Android build to `.github/workflows/claude-build.yml` and pass the `.apk` to `release.py package --apk`; the ZIP already has the `Android/` folder |
| 8 | Updates | None inside the app: Android APKs do not update themselves under the house rules |

## Open questions for later

| SrNo. | Question |
|---|---|
| 1 | Does the phone read the dashcam card through a reader, or does the Qubo phone app's download folder hold the clips? |
| 2 | Is saving as one file needed on the phone, or only watching? |
