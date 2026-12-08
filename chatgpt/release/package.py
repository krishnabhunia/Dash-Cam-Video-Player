"""Build a versioned Windows x64 archive. Never creates a tag or publishes files."""
from __future__ import annotations
import argparse
import json
from pathlib import Path
import os
import re
import shutil
import subprocess
import tempfile
import zipfile

from build_media import BUILD, RELEASE, ROOT, is_prepared, prepare, sha256


def publish(version: str, iscc: Path | str, offline_restore: bool):
    output = ROOT / "artifacts"
    output.mkdir(exist_ok=True)
    media = BUILD / "prefix/bin"
    if not is_prepared():
        prepare()
    # On a clean build, only compile once. Fail closed if a cached tool lacks a required codec.
    for switch, feature in [("-encoders", "libx264"), ("-encoders", "s302m"), ("-encoders", "flac"), ("-bsfs", "setts"), ("-filters", "hstack")]:
        capabilities = subprocess.check_output([media / "ffmpeg.exe", "-hide_banner", switch], text=True, creationflags=subprocess.CREATE_NO_WINDOW)
        if not re.search(r"\b" + feature + r"\b", capabilities):
            raise RuntimeError(f"Re-run build_media.py: missing media capability {feature}")
    bootstrap = output / "webview2-bootstrap.exe"
    if not bootstrap.exists():
        subprocess.run(["curl.exe", "-fsSL", "--retry", "2", "-o", bootstrap, "https://go.microsoft.com/fwlink/p/?LinkId=2124703"], check=True, creationflags=subprocess.CREATE_NO_WINDOW)
    # Check the mutable Evergreen endpoint against Windows trust and the Microsoft publisher.
    verify = "$s=Get-AuthenticodeSignature -LiteralPath $env:QUBO_BOOTSTRAP; if ($s.Status -ne 'Valid' -or $s.SignerCertificate.Subject -notmatch '(?:^|, )CN=Microsoft Corporation(?:,|$)') { throw 'Invalid WebView2 bootstrapper signature' }"
    subprocess.run([shutil.which("pwsh") or "powershell.exe", "-NoProfile", "-NonInteractive", "-Command", verify], check=True, creationflags=subprocess.CREATE_NO_WINDOW,
                   env={**os.environ, "QUBO_BOOTSTRAP": str(bootstrap)})
    zip_name = f"Qubo_Player_{version}.zip"
    target = output / zip_name
    with tempfile.TemporaryDirectory(prefix="package-", dir=output) as work:
        stage = Path(work)
        portable, installer = stage / "portable", stage / "windows-x64"
        installer.mkdir()
        project = ROOT / "App/QuboPlayer.csproj"
        args = ["dotnet", "publish", project, "-c", "Release", "-r", "win-x64", "--self-contained", "-o", portable,
                "--artifacts-path", stage / "dotnet", f"-p:PathMap={ROOT}=/_/chatgpt",
                f"-p:Version={version}", f"-p:InformationalVersion={version}", "-p:IncludeSourceRevisionInInformationalVersion=false",
                "-p:DebugType=None", "-p:DebugSymbols=false", "-p:SatelliteResourceLanguages=en"]
        if offline_restore:
            args.extend(["-p:RestoreIgnoreFailedSources=true", "-p:NuGetAudit=false"])
        subprocess.run(args, check=True, creationflags=subprocess.CREATE_NO_WINDOW)
        filename = f"Qubo_Player_{version}.exe"
        (portable / "Qubo.exe").rename(portable / filename)
        tools = portable / "tools"
        tools.mkdir(exist_ok=True)
        for file in ("ffmpeg.exe", "ffprobe.exe"):
            shutil.copy2(media / file, tools)
        shutil.copy2(bootstrap, tools / "MicrosoftEdgeWebview2Setup.exe")
        sources = tools / "corresponding-source"
        sources.mkdir()
        for name in ("ffmpeg.tar.gz", "zlib.tar.gz", "x264.tar.gz"):
            shutil.copy2(BUILD / name, sources)
        shutil.copy2(BUILD / "provenance.json", sources)
        for name in ("build_media.py", "media-build.sh", "THIRD-PARTY.md"):
            shutil.copy2(RELEASE / name, sources)
        for source, name in [(next(BUILD.glob("FFmpeg-*/COPYING.GPLv2")), "FFmpeg-COPYING.GPLv2"),
                             (next(BUILD.glob("x264-*/COPYING")), "x264-COPYING"),
                             (BUILD / "w64devkit/COPYING.MinGW-w64-runtime.txt", "COPYING.MinGW-w64-runtime.txt")]:
            shutil.copy2(source, sources / name)
        sdk = Path(os.environ.get("NUGET_PACKAGES") or Path.home() / ".nuget/packages")
        libraries = json.loads((portable / "Qubo.deps.json").read_text(encoding="utf-8-sig"))["libraries"]
        for coordinate in libraries:
            package, package_version = coordinate.lower().removeprefix("runtimepack.").split("/", 1)
            if package not in ("microsoft.netcore.app.runtime.win-x64", "microsoft.windowsdesktop.app.runtime.win-x64", "microsoft.web.webview2"):
                continue
            notice_dir = sources / package
            for item in (sdk / package / package_version).iterdir():
                if item.name.lower() in ("license.txt", "license", "license.md", "notice.txt", "thirdpartynotices.txt", "third-party-notices.txt", "third-party notices.txt"):
                    notice_dir.mkdir(exist_ok=True)
                    shutil.copy2(item, notice_dir / item.name)
        # List each external payload file explicitly. Installing never includes unrelated files beside the download.
        lines = []
        for item in sorted(portable.rglob("*")):
            if not item.is_file(): continue
            relative = item.relative_to(portable)
            dest = "{app}" if relative.parent == Path(".") else "{app}\\" + str(relative.parent)
            installed = "Qubo.exe" if relative == Path(filename) else item.name
            lines.append(f'Source: "{{src}}\\..\\portable\\{relative}"; DestDir: "{dest}"; DestName: "{installed}"; ExternalSize: {item.stat().st_size}; Flags: external ignoreversion')
        (stage / "payload.iss").write_text("\n".join(lines), encoding="utf-8-sig")
        shutil.copy2(RELEASE / "setup.iss", stage)
        subprocess.run([iscc, "/Q", f"/DPackageVersion={version}", f"/O{installer}", stage / "setup.iss"], check=True, creationflags=subprocess.CREATE_NO_WINDOW)
        archive_file = stage / zip_name
        with zipfile.ZipFile(archive_file, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
            for folder in (portable, installer):
                for p in sorted(folder.rglob("*")):
                    if p.is_file():
                        archive.write(p, p.relative_to(stage).as_posix())
        with zipfile.ZipFile(archive_file) as archive:
            required = {f"portable/{filename}", f"windows-x64/{filename}", "portable/ui/index.html", "portable/tools/ffmpeg.exe",
                        "portable/tools/ffprobe.exe", "portable/tools/MicrosoftEdgeWebview2Setup.exe"}
            if missing := required.difference(archive.namelist()):
                raise RuntimeError(f"Package is missing {sorted(missing)}")
            if archive.testzip() is not None:
                raise RuntimeError("Package CRC verification failed")
        archive_file.replace(target)
    print(f"{target}\n{target.stat().st_size:,} bytes\nSHA256 {sha256(target)}")

if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--version", default="1.0.0")
    p.add_argument("--iscc", default=os.environ.get("ISCC") or shutil.which("iscc") or r"C:\Program Files (x86)\Inno Setup 6\ISCC.exe")
    p.add_argument("--offline-restore", action="store_true", help="Use an existing NuGet cache when offline.")
    a = p.parse_args()
    if not re.fullmatch(r"\d+\.\d+\.\d+(?:-beta\.\d+)?", a.version):
        p.error("Expected x.y.z or x.y.z-beta.n")
    publish(a.version, a.iscc, a.offline_restore)
