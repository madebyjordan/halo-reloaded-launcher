"""Build and check the self-contained Halo Reloaded installers, one platform at a time."""
import argparse
import hashlib
import os
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET

BASE = Path(__file__).resolve().parent
OUT = BASE / "out"
NAMES = {"win-x64": "HaloReloaded-Setup.exe", "linux-x64": "HaloReloaded-Linux-x86_64.run"}
VERSION = ET.parse(BASE / "HaloReloaded.csproj").findtext("./PropertyGroup/Version")


def check(path, rid):
    windows = rid == "win-x64"
    with path.open("rb") as file:
        header = file.read(64)
        if windows:
            file.seek(struct.unpack_from("<I", header, 60)[0])
            valid = header[:2] == b"MZ" and file.read(6) == b"PE\0\0\x64\x86"
        else:
            valid = header[:6] == b"\x7fELF\x02\x01" and header[18:20] == b"\x3e\x00"
        file.seek(-128 * 1024, os.SEEK_END)
        manifest = file.read()
        expected = [b"HaloReloaded.dll", b"Avalonia.Controls.dll", b"QRCoder.dll",
                    b"libSkiaSharp.dll" if windows else b"libSkiaSharp.so",
                    b"SDL2.dll" if windows else b"libSDL2-2.0.so",
                    b"System.Private.CoreLib.dll", b"HaloReloaded.deps.json"]
        if not valid or any(name not in manifest for name in expected):
            raise ValueError(f"Invalid {rid} executable or missing bundle components")
        file.seek(0)
        sha = hashlib.sha256()
        for block in iter(lambda: file.read(128 * 1024), b""):
            sha.update(block)
    if sys.platform == ("win32" if windows else "linux"):
        with tempfile.TemporaryDirectory(prefix="HaloReloaded-check-") as temp:
            env = dict(os.environ, DOTNET_BUNDLE_EXTRACT_BASE_DIR=temp)
            subprocess.run([str(path), "--check-package", VERSION], env=env, check=True, timeout=60)
        print("Passed native package smoke test.")
    return sha.hexdigest()


def build(rid, args):
    folder = OUT / rid
    options = ["-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true",
               "-p:EnableCompressionInSingleFile=true", "-p:PublishReadyToRun=false", "-p:DebugType=None",
               "-p:BuildInParallel=false", "-p:UseSharedCompilation=false", "-p:RestoreDisableParallel=true",
               "-p:CreateHardLinksForCopyFilesToOutputDirectoryIfPossible=true",
               "-p:RunAnalyzers=false", "-m:1", "-v:minimal"]
    if args.offline:
        packages = os.environ.get("NUGET_PACKAGES") or Path.home() / ".nuget" / "packages"
        options.extend([f"-p:RestoreSources={packages}", "-p:NuGetAudit=false"])
    env = dict(os.environ, DOTNET_PROCESSOR_COUNT="1", MSBUILDDISABLENODEREUSE="1",
               DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER="1", DOTNET_gcServer="0", DOTNET_GCConserveMemory="7")
    subprocess.run([args.dotnet, "publish", "HaloReloaded.csproj", "-c", "Release", "-r", rid,
                    "--self-contained", "true", "-o", str(folder), *options],
                   cwd=BASE, env=env, check=True)
    finish(rid)


def finish(rid):
    folder = OUT / rid
    source = folder / ("HaloReloaded.exe" if rid == "win-x64" else "HaloReloaded")
    final = OUT / NAMES[rid]
    if list(folder.iterdir()) != [source]:
        raise ValueError(f"Expected one self-contained executable in {folder}")
    digest = check(source, rid)
    source.replace(final)
    if os.name != "nt" and rid == "linux-x64":
        final.chmod(0o755)
    (OUT / (final.name + ".sha256")).write_bytes(f"{digest}  {final.name}\n".encode("ascii"))
    # Upload this small pointer last. A partially replaced release fails the size/hash check.
    (OUT / (final.name + ".update")).write_bytes(f"{VERSION} {final.stat().st_size} {digest}\n".encode("ascii"))
    print(f"{final} ({final.stat().st_size:,} bytes)\nSHA-256 {digest}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dotnet", default="dotnet", help="Path to the .NET 8 SDK host")
    parser.add_argument("--offline", action="store_true", help="Use the local NuGet package cache")
    parser.add_argument("--versioned", action="store_true", help="Keep this release separate under out/<version>")
    parser.add_argument("--platform", choices=[*NAMES, "macos"], help="Default is Windows and Linux, or universal on macOS")
    options = parser.parse_args()
    if options.versioned:
        OUT = OUT / VERSION
    if options.platform == "macos" or (options.platform is None and sys.platform == "darwin"):
        script = BASE / "macos/release.py"
        subprocess.run([sys.executable, str(script), "--output", str(OUT),
                        "--dotnet", options.dotnet, *(["--offline"] if options.offline else [])], check=True)
    else:
        for target in ([options.platform] if options.platform else NAMES):
            build(target, options)
