"""Exercise portable extraction and per-user installer copying in an isolated folder."""
import hashlib
from pathlib import Path
import subprocess
import sys
import tempfile
import zipfile

def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").digest()

if __name__ == "__main__":
    archive = Path(sys.argv[1]).resolve(strict=True)
    filename = archive.stem + ".exe"
    with tempfile.TemporaryDirectory(prefix="smoke-", dir=archive.parent) as scratch:
        root = Path(scratch)
        with zipfile.ZipFile(archive) as package:
            package.extractall(root)
        exe = root / "portable" / filename
        installer = root / "windows-x64" / filename
        installed = root / "installed"
        subprocess.run([installer, "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/NOICONS",
                        "/QuboPackageSmoke=1", f"/DIR={installed}", f"/LOG={root / 'install.log'}"],
                       check=True, timeout=120)
        if digest(exe) != digest(installed / "Qubo.exe"):
            raise RuntimeError("Installed app differs from portable app")
        if not (installed / "installed.flag").exists():
            raise RuntimeError("Installed marker missing")
        for file in ["Qubo.dll", "tools/ffmpeg.exe", "tools/ffprobe.exe", "tools/MicrosoftEdgeWebview2Setup.exe", "ui/index.html"]:
            if digest(root / "portable" / file) != digest(installed / file):
                raise RuntimeError(f"Installed file differs: {file}")
        for tool in ("ffmpeg", "ffprobe"):
            result = subprocess.check_output([installed / "tools" / (tool + ".exe"), "-version"], text=True)
            print(result.splitlines()[0])
    print("PASS: portable payload, silent Windows setup, installed marker, required files and media engine versions")
