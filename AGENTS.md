# Notes for anyone (person or AI) changing this repository

- Layout: `docs/`, `windows/`, `macOS/`, `android/` and `common/` (with `src/`, `tests/`, `scripts/`). Shared code goes in `common/`, platform-only code in its platform folder. `docs/PLATFORMS.md` says what each platform still needs.
- Stack: C#, .NET 10, Avalonia 12, VLC (LibVLCSharp) for playing, FFmpeg (a separate program) for joining. Everything testable without a window is in `DashCamVideoPlayer.Core`.
- Versions are worked out by `common/scripts/release.py` from commit messages. Use Conventional Commits (`feat:`, `fix:`, …). Never hand-edit a version.
- A change that adds a feature must update `docs/FEATURES.md` and `docs/CHANGELOG.md`; the pipeline fails otherwise. Keep those two files to headings (`#`, `##`) and bullets (`- `): the Info window shows them as they are.
- After a UI change, run the self-test and look at the pictures:
  `dotnet run --project common/src/DashCamVideoPlayer.App -- --smoke-test <folder> --data-dir <folder>`
  It needs FFmpeg (next to the program or on the PATH) and VLC. It makes its own sample card, plays it, saves videos and fails when text or a control is cut off.
- The dashcam folder is read-only for the app, always. No code may write to, rename or delete anything under the card's folder. The self-test counts the card's files before and after saving.
- Clip order comes from the Unix seconds in the file name (`H1126_1796277404.mp4`), never from file dates. `H` is front, `.M` front preview (hidden file), `L` rear. Emergency clips live in `Emergency/Front` and `Emergency/Rear` with no day folders; they are the missing minutes of a drive and are played and saved in their place (`DayTimeline`).
- `PlayerController` (Core) holds every playing rule and is unit-tested with a stand-in engine. `VlcEngine` raises its events on the window's thread and must never call VLC from inside a VLC callback.
- VLC gives the app plain pixels (`SetVideoFormatCallbacks` / `SetVideoCallbacks`); the window shows them in an `Image`. Do not switch to a native video window: text is drawn over the video, and the same engine must run on macOS and Android.
- Saving writes to `~saving-<name>` and renames at the end. An existing video is never replaced (`SaveRunner.FreeName`). A failed or cancelled save removes its unfinished file.
- This repository uses Git's SHA-256 format. `Directory.Build.props` switches off the SDK's Source Link step, which only understands SHA-1.
- Updating and downgrading are two separate pipelines with two windows (Krishna, 2 Dec 2026): `UpdatePipeline` with `UpdateWindow` (only newer versions; filters All, New Release, Beta Updates) and `DowngradePipeline` with `DowngradeWindow` (only older versions; filters All Older Version, Old Beta Version, Old Release Version). Keep the filter names exactly. A downgrade always asks, saves a copy of the settings and sets `UpdatePause`, which ends only with Resume updates. The self-test opens both windows with sample releases and must never use the network.
