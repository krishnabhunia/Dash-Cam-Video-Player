# Build Qubo Player for Windows x64

Use Windows x64 with a .NET SDK supporting .NET 8, Python 3.11 or later, Git for Windows, 7-Zip and Inno Setup 6. Run from the repository root in PowerShell. The initial stable version is 1.0.0.

```powershell
python chatgpt/release/build_media.py
dotnet run -c Release --project chatgpt/Tests/Qubo.Timeline.Tests.csproj
$tools = (Resolve-Path chatgpt/artifacts/media-build/prefix/bin).Path
dotnet run -c Release --project chatgpt/Media/Tests/Qubo.Media.Tests.csproj -- "$tools/ffmpeg.exe" "$tools/ffprobe.exe"
node --test chatgpt/ui/tests/timeline.test.mjs
python chatgpt/release/package.py --version 1.0.0
python chatgpt/release/smoke_package.py chatgpt/artifacts/Qubo_Player_1.0.0.zip
```

The tools are compiled from verified source into `chatgpt/artifacts/media-build`. The package step fetches the Microsoft WebView2 bootstrapper and verifies its Microsoft Authenticode signature. A custom Inno compiler location can be supplied with `--iscc`. A machine with the exact NuGet dependencies cached can pass `--offline-restore` to the package step.

Extract **Qubo_Player_1.0.0.zip** from `chatgpt/artifacts/`. Inside `portable/`, open the versioned player. Inside `windows-x64/`, open the versioned installer for a per-user installation. The installer uses the adjacent portable payload, so keep both folders together when running it. A PC that already has WebView2 can play and export offline. Initial WebView2 installation requires an internet connection.

`version.py` uses reachable `qubo-v*` stable tags and conventional commit messages to calculate the next semantic version. Breaking changes increase the major number, features increase the minor number, and other changes increase the patch number. Pass `--beta-number N` for a PR build. The update feed accepts only newer Qubo assets with a SHA-256 digest in this repository. Enabling beta updates includes PR prereleases. Installed updates use the per-user installer. Portable updates open a new versioned sibling folder.

The [Qubo Player Windows workflow](../../.github/workflows/qubo-player.yml) runs on GitHub-hosted Windows for pull requests to `main` and pushes to `main` that change `chatgpt/` or the workflow itself. It tests the player and bundled media tools, builds the ZIP, and checks the portable and installed files. A successful same-repository PR build publishes a beta. A successful build on `main` publishes the stable version.
