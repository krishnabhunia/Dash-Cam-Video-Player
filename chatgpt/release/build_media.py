"""Prepare the Windows-only FFmpeg tools with all their corresponding source."""
from __future__ import annotations
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import urllib.request
import zipfile

RELEASE = Path(__file__).resolve().parent
ROOT = RELEASE.parent
BUILD = ROOT / "artifacts/media-build"
ASSETS = {
    "toolchain.7z.exe": ("https://github.com/skeeto/w64devkit/releases/download/v2.6.0/w64devkit-x64-2.6.0.7z.exe", "bb212f0012a9324b8cf4104a76c07199d9c17607b4c5755632108d0432359beb"),
    "nasm.zip": ("https://www.nasm.us/pub/nasm/releasebuilds/2.16.03/win64/nasm-2.16.03-win64.zip", "3ee4782247bcb874378d02f7eab4e294a84d3d15f3f6ee2de2f47a46aa7226e6"),
    "ffmpeg.tar.gz": ("https://codeload.github.com/FFmpeg/FFmpeg/tar.gz/946fcce07b6dcd0331c8cc609192aeff5e1924f8", "0aa2b1de2a5698b20a23e93d539a9a8e82ca0117496c5bdf05d198805f42bb3b"),
    "x264.tar.gz": ("https://codeload.github.com/mirror/x264/tar.gz/31e19f92f00c7003fa115047ce50978bc98c3a0d", "d053c9d86988d6bc78237ca5205865c5ddf99c98ef4cd9927eec8f6d388f6dd9"),
    "zlib.tar.gz": ("https://codeload.github.com/madler/zlib/tar.gz/51b7f2abdade71cd9bb0e7a373ef2610ec6f9daf", "d9e270d46252734aa49770fbc544125391617956266f220bd63216c834f3a522"),
}

def sha256(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()

def media_manifest():
    return {
        "recipe": sha256(RELEASE / "media-build.sh"),
        "inputs": {name: sha256(BUILD / name) for name in ASSETS},
        "tools": {exe: sha256(BUILD / "prefix/bin" / exe) for exe in ("ffmpeg.exe", "ffprobe.exe")},
    }

def is_prepared():
    try:
        manifest = json.loads((BUILD / "provenance.json").read_text())
        return all(manifest["inputs"].get(name) == cfg[1] for name, cfg in ASSETS.items()) and manifest == media_manifest()
    except (OSError, KeyError, TypeError, ValueError):
        return False

def prepare():
    BUILD.mkdir(parents=True, exist_ok=True)
    for name, (url, expected) in ASSETS.items():
        path = BUILD / name
        if not path.exists() or sha256(path) != expected:
            tmp = path.with_suffix(".partial")
            urllib.request.urlretrieve(url, tmp)
            if sha256(tmp) != expected:
                raise RuntimeError(f"{name}: upstream download does not match the pinned checksum")
            tmp.replace(path)
    if not (BUILD / "w64devkit/bin/gcc.exe").exists():
        seven = shutil.which("7z") or r"C:\Program Files\7-Zip\7z.exe"
        subprocess.run([seven, "x", "-y", "toolchain.7z.exe"], cwd=BUILD, check=True)
    if not (BUILD / "nasm/nasm-2.16.03/nasm.exe").exists():
        with zipfile.ZipFile(BUILD / "nasm.zip") as source:
            source.extractall(BUILD / "nasm")
    for name in ("ffmpeg", "x264", "zlib"):
        subprocess.run(["tar", "-xzf", name + ".tar.gz"], cwd=BUILD, check=True)
    bash = Path(r"C:\Program Files\Git\bin\bash.exe")
    if not bash.exists():
        bash = Path(shutil.which("git")).resolve().parents[1] / "bin/bash.exe"
    subprocess.run([str(bash), str(RELEASE / "media-build.sh").replace("\\", "/")], cwd=BUILD, check=True)
    for exe in ("ffmpeg", "ffprobe"):
        subprocess.run([BUILD / f"prefix/bin/{exe}.exe", "-version"], check=True)
    (BUILD / "provenance.json").write_text(json.dumps(media_manifest(), indent=2), encoding="utf-8")

if __name__ == "__main__":
    if sys.platform != "win32":
        sys.exit("Run on Windows x64 with Git for Windows, 7-Zip and Python 3.11 or later.")
    prepare()
