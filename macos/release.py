#!/usr/bin/env python3
"""Build, sign and verify a universal Halo Reloaded disk image."""
import argparse
import hashlib
import os
from pathlib import Path
import plistlib
import re
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET

HERE = Path(__file__).resolve().parent
LAUNCHER = HERE.parent
ARCHES = {"arm64": "osx-arm64", "x86_64": "osx-x64"}

LAUNCHER_ID = "io.github.madebyjordan.haloreloaded"
DMG = "HaloReloaded.dmg"
RUNTIME_FILES = ("HaloReloaded.dll", "HaloReloaded.deps.json", "HaloReloaded.runtimeconfig.json", "QRCoder.dll",
                 "libhostfxr.dylib", "libhostpolicy.dylib", "libcoreclr.dylib",
                 "libAvaloniaNative.dylib", "libSkiaSharp.dylib", "libHarfBuzzSharp.dylib", "libSDL2-2.0.dylib")


def run(*args, **kwargs):
    subprocess.run([str(arg) for arg in args], check=True, **kwargs)


def verify_arch(binary, cpu):
    # Apple lipo treats everything after -verify_arch as architecture names.
    run("lipo", binary, "-verify_arch", cpu)


def digest(path):
    h = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(256 * 1024), b""):
            h.update(block)
    return h.hexdigest()


def version():
    result = ET.parse(LAUNCHER / "HaloReloaded.csproj").findtext("./PropertyGroup/Version")
    if not re.fullmatch(r"\d{1,5}\.\d{1,5}\.\d{1,5}", result or ""):
        raise ValueError("Set a three-part launcher version.")
    return result


def write_metadata(image):
    size = image.stat().st_size
    if not 0 < size <= 512 * 1024 * 1024:
        raise ValueError(f"Unexpected package size for {image.name}")
    checksum = digest(image)
    image.with_suffix(".dmg.sha256").write_bytes(f"{checksum}  {image.name}\n".encode("ascii"))
    image.with_suffix(".dmg.update").write_bytes(f"{version()} {size} {checksum}\n".encode("ascii"))


def sign(path, identity, entitlements=None):
    args = ["codesign", "--force", "--sign", identity]
    if identity != "-":
        args.extend(["--timestamp", "--options", "runtime"])
    if entitlements:
        args.extend(["--entitlements", entitlements])
    run(*args, path)


def launcher_icon(staging, resources):
    png = staging / "launcher.png"
    icons = staging / "HaloReloaded.iconset"
    icons.mkdir()
    source = LAUNCHER / "Art/halo3.svg"
    if shutil.which("rsvg-convert"):
        run("rsvg-convert", "-w", "1024", "-h", "1024", source, "-o", png)
    else:
        run("sips", "-s", "format", "png", source, "--out", png, stdout=subprocess.DEVNULL)
    for size in (16, 32, 128, 256, 512):
        for factor, suffix in ((1, ""), (2, "@2x")):
            run("sips", "-z", size * factor, size * factor, png, "--out",
                icons / f"icon_{size}x{size}{suffix}.png", stdout=subprocess.DEVNULL)
    run("iconutil", "-c", "icns", icons, "-o", resources / "HaloReloaded.icns")


def check_runtime(folder, arch):
    for filename in RUNTIME_FILES:
        item = folder / filename
        if item.is_symlink() or not item.is_file() or not item.stat().st_size:
            raise ValueError(f"The {arch} runtime is missing {filename}")


def runtime_binaries(folder):
    # .NET ships createdump as a native executable without a .dylib suffix.
    # Apple checks its signature separately even inside Contents/Resources.
    for binary in sorted(folder.rglob("*")):
        if binary.name == "createdump" or binary.suffix == ".dylib":
            if binary.is_symlink() or not binary.is_file():
                raise ValueError(f"Invalid native runtime file: {binary.name}")
            yield binary


def publish_runtime(args, arch, folder, identity):
    env = dict(os.environ, DOTNET_PROCESSOR_COUNT="1", MSBUILDDISABLENODEREUSE="1",
               DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER="1",
               DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="1", DOTNET_gcServer="0")
    flags = ["-m:1", "-p:BuildInParallel=false", "-p:UseSharedCompilation=false", "-p:RestoreDisableParallel=true",
             "-p:DebugType=None", "-p:DebugSymbols=false", "-p:PublishSingleFile=false", "-v:minimal"]
    if args.offline:
        cache = os.environ.get("NUGET_PACKAGES") or Path.home() / ".nuget/packages"
        flags += [f"-p:RestoreSources={cache}", "-p:NuGetAudit=false"]
    run(args.dotnet, "publish", "HaloReloaded.csproj", "-c", "Release", "-r", ARCHES[arch],
        "--self-contained", "true", "-o", folder, *flags, env=env, cwd=LAUNCHER)
    # The universal host replaces the per-architecture launcher executables.
    (folder / "HaloReloaded").unlink()
    check_runtime(folder, arch)
    for binary in runtime_binaries(folder):
        verify_arch(binary, arch)
        sign(binary, identity)


def launcher_image(args, staging, identity):
    root = staging / "launcher"
    app = root / "Halo Reloaded.app"
    contents = app / "Contents"
    resources = contents / "Resources"
    resources.mkdir(parents=True)
    binary = contents / "MacOS/HaloReloaded"
    binary.parent.mkdir()
    info = dict(CFBundleName="Halo Reloaded", CFBundleDisplayName="Halo Reloaded", CFBundleExecutable=binary.name,
                CFBundleIdentifier=LAUNCHER_ID, CFBundlePackageType="APPL", CFBundleIconFile="HaloReloaded.icns",
                CFBundleVersion=version(), CFBundleShortVersionString=version(), NSHighResolutionCapable=True,
                NSLocalNetworkUsageDescription="Find your other Halo Reloaded launcher and copy a profile when you choose Sync Profiles.",
                LSMinimumSystemVersion="14.4", LSApplicationCategoryType="public.app-category.games")
    (contents / "Info.plist").write_bytes(plistlib.dumps(info))
    shutil.copyfile(LAUNCHER / "LICENSE", resources / "LICENSE.txt")
    launcher_icon(staging, resources)
    for arch in ARCHES:
        publish_runtime(args, arch, resources / "Runtime" / arch, identity)
    run("clang", "-arch", "arm64", "-arch", "x86_64", "-mmacosx-version-min=14.4", "-O2", "-Wall", "-Werror",
        LAUNCHER / "macos/main.c", "-o", binary)
    sign(app, identity, LAUNCHER / "macos/entitlements.plist")
    run("codesign", "--verify", "--deep", "--strict", "--all-architectures", app)
    run(binary, "--check-package", version(), timeout=60)
    (root / "Applications").symlink_to("/Applications")
    image = staging / DMG
    run("hdiutil", "create", "-quiet", "-volname", "Halo Reloaded", "-fs", "HFS+", "-format", "UDZO",
        "-srcfolder", root, image)
    if identity != "-":
        run("codesign", "--force", "--sign", identity, "--timestamp", "--identifier", LAUNCHER_ID + ".diskimage", image)


def notarize(image):
    profile = os.environ.get("MAC_NOTARY_PROFILE")
    if profile:
        auth = ["--keychain-profile", profile]
    else:
        auth = ["--key", os.environ["MAC_NOTARY_KEY_FILE"], "--key-id", os.environ["MAC_NOTARY_KEY_ID"],
                "--issuer", os.environ["MAC_NOTARY_ISSUER_ID"]]
    run("xcrun", "notarytool", "submit", image, *auth, "--wait", "--timeout", "45m")
    run("xcrun", "stapler", "staple", image)
    run("xcrun", "stapler", "validate", image)
    run("spctl", "--assess", "--type", "open", "--context", "context:primary-signature", image)


def verify_bundle(app):
    with (app / "Contents/Info.plist").open("rb") as stream:
        info = plistlib.load(stream)
    expected = version()
    if (info["CFBundleIdentifier"] != LAUNCHER_ID or info["CFBundleExecutable"] != "HaloReloaded" or
            info["CFBundleShortVersionString"] != expected or info["CFBundleVersion"] != expected or
            info.get("CFBundlePackageType") != "APPL" or info["LSMinimumSystemVersion"] != "14.4"):
        raise ValueError(f"Unexpected app metadata in {app.name}")
    run("codesign", "--verify", "--deep", "--strict", "--all-architectures", app)
    for cpu in ARCHES:
        verify_arch(app / "Contents/MacOS/HaloReloaded", cpu)
        runtime = app / "Contents/Resources/Runtime" / cpu
        check_runtime(runtime, cpu)
        for binary in runtime_binaries(runtime):
            verify_arch(binary, cpu)
            run("codesign", "--verify", "--strict", "--all-architectures", binary)
    for file in app.rglob("*"):
        if file.suffix.lower() in {".map", ".iso", ".xex", ".pe", ".pack", ".bik"}:
            raise ValueError(f"Player-supplied content is not permitted in a release: {file.name}")


def verify_image(image, signed):
    run("hdiutil", "verify", image, stdout=subprocess.DEVNULL)
    if signed:
        run("codesign", "--verify", "--strict", image)
    # Do not recursively clean up the mounted filesystem, even on a failed detach.
    mount = Path(tempfile.mkdtemp(prefix="halo3-verify-"))
    run("hdiutil", "attach", "-readonly", "-nobrowse", "-noautoopen", "-mountpoint", mount, image,
        stdout=subprocess.DEVNULL)
    try:
        app = mount / "Halo Reloaded.app"
        verify_bundle(app)
        run(app / "Contents/MacOS/HaloReloaded", "--check-package", version(), timeout=60)
    finally:
        run("hdiutil", "detach", mount)
        if mount.exists():
            mount.rmdir()


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--output", type=Path, required=True)
    cli.add_argument("--dotnet", default="dotnet")
    cli.add_argument("--offline", action="store_true", help="Use the local NuGet cache")
    cli.add_argument("--notarize", action="store_true", help="Notarize and staple before hashing")
    options = cli.parse_args()
    identity = os.environ.get("SIGN_IDENTITY") or "-"
    if options.notarize and identity == "-":
        cli.error("Notarization requires SIGN_IDENTITY.")
    if sys.platform != "darwin":
        cli.error("Mac builds require macOS with Xcode command line tools.")
    output = options.output.resolve()
    output.mkdir(exist_ok=True, parents=True)
    names = [DMG, DMG + ".sha256", DMG + ".update"]
    for name in names:
        if os.path.lexists(output / name):
            cli.error(f"Choose a fresh output directory. {name} already exists.")
    with tempfile.TemporaryDirectory(prefix=".mac-build-", dir=output) as temp:
        staging = Path(temp)
        launcher_image(options, staging, identity)
        image = staging / DMG
        if options.notarize:
            notarize(image)
        verify_image(image, identity != "-")
        write_metadata(image)
        for name in names:
            (staging / name).rename(output / name)
            print(output / name)


if __name__ == "__main__":
    main()
