# Third-party parts

The Windows download carries these parts next to the app's own code.

| Part | Used for | Licence | Source |
|---|---|---|---|
| VLC (libVLC), by VideoLAN | Playing the clips | LGPL 2.1 or later | https://www.videolan.org/vlc/libvlc.html |
| LibVLCSharp, by VideoLAN | The link between the app and VLC | LGPL 2.1 or later | https://code.videolan.org/videolan/LibVLCSharp |
| FFmpeg (GPL build from BtbN/FFmpeg-Builds) | Joining clips into one file, and Compact quality | GPL 3 | https://ffmpeg.org and https://github.com/BtbN/FFmpeg-Builds |
| Avalonia | The windows | MIT | https://github.com/AvaloniaUI/Avalonia |
| .NET | The runtime | MIT | https://github.com/dotnet/runtime |

- FFmpeg is a separate program (`ffmpeg.exe`) that the app starts; the app does not link to it.
- The pipeline downloads FFmpeg when it builds a release, so the exact FFmpeg version is the newest build on the day of the release. Its source code is available from the two links above.
- VLC and FFmpeg are trademarks of their owners. This app is not made or endorsed by them, or by Qubo.
