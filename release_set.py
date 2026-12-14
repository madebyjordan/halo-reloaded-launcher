#!/usr/bin/env python3
"""Check one Windows, Linux and universal Mac release. Only CI can promote a set."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile
import uuid

from publish import NAMES, VERSION

REPO = "madebyjordan/halo-reloaded-launcher"
TAG = "halo-reloaded"
PACKAGES = (*NAMES.values(), "HaloReloaded.dmg")
POINTERS = tuple(name + ".update" for name in PACKAGES)
FILES = tuple(name + ext for name in PACKAGES for ext in ("", ".sha256")) + POINTERS
VERSION_RE = r"(?:0|[1-9][0-9]{0,4})(?:\.(?:0|[1-9][0-9]{0,4})){2}"


def digest(path):
    h = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(256 * 1024), b""):
            h.update(block)
    return h.hexdigest()


def verify(folder):
    if not re.fullmatch(VERSION_RE, VERSION):
        raise ValueError("Set a canonical three-part launcher version.")
    for name in FILES:
        path = folder / name
        if path.is_symlink() or not path.is_file():
            raise ValueError(f"Missing or invalid launcher asset: {name}")
    hashes = {}
    for name in PACKAGES:
        path = folder / name
        size = path.stat().st_size
        limit = 512 if name.endswith(".dmg") else 160
        if not 0 < size <= limit * 1024 * 1024:
            raise ValueError(f"Invalid launcher size: {name}")
        sha = hashes[name] = digest(path)
        expected = {".sha256": f"{sha}  {name}\n", ".update": f"{VERSION} {size} {sha}\n"}
        for ext, text in expected.items():
            sidecar = folder / (name + ext)
            data = text.encode("ascii")
            if sidecar.stat().st_size != len(data) or sidecar.read_bytes() != data:
                raise ValueError(f"Version, size or checksum mismatch: {sidecar.name}")
            hashes[sidecar.name] = hashlib.sha256(data).hexdigest()
    return hashes


def check_versions(assets, read):
    for name in POINTERS:
        if name not in assets:
            continue
        asset = assets[name]
        if not 0 < asset["size"] <= 256:
            raise ValueError(f"Invalid published pointer size: {name}")
        match = re.fullmatch(rf"({VERSION_RE}) [1-9][0-9]{{0,8}} [a-f0-9]{{64}}\r?\n?", read(asset))
        if not match:
            raise ValueError(f"Invalid published pointer: {name}")
        previous = match.group(1)
        if tuple(map(int, previous.split("."))) >= tuple(map(int, VERSION.split("."))):
            raise ValueError(f"{name} already advertises {previous}. Increase the launcher version.")


def check_remote(assets, hashes, prefix=""):
    for name in FILES:
        asset = assets.get(prefix + name)
        if not asset or asset.get("state") != "uploaded" or asset.get("digest") != "sha256:" + hashes[name]:
            raise ValueError(f"Uploaded asset failed verification: {prefix}{name}")


class Channel:
    """Only the fixed, editable launcher prerelease can receive these assets."""
    api = f"repos/{REPO}/releases"

    @staticmethod
    def gh(*args):
        return subprocess.check_output(["gh", *args], text=True, env=dict(os.environ, GH_REPO=REPO))

    def current(self, *, draft=False):
        endpoint = f"{self.api}/tags/{TAG}"
        if draft:
            identifier = self.gh("release", "view", TAG, "--json", "databaseId", "--jq", ".databaseId").strip()
            if not identifier.isdecimal():
                raise ValueError("Cannot locate the draft launcher release.")
            endpoint = f"{self.api}/{identifier}"
        try:
            release = json.loads(self.gh("api", endpoint))
        except subprocess.CalledProcessError as error:
            if not draft and str(json.loads(error.output or "{}").get("status")) == "404":
                return None
            raise
        if (release.get("tag_name") != TAG or release.get("draft") is not draft or release.get("immutable")
                or release.get("prerelease") is not True):
            raise ValueError("Expected an editable halo-reloaded prerelease.")
        return {asset["name"]: asset for asset in release["assets"]}

    def create(self, paths):
        self.gh("release", "create", TAG, *paths, "--draft", "--target", os.environ["GITHUB_SHA"],
                "--title", "Halo Reloaded", "--notes", "Halo Reloaded launcher for Windows, Linux and macOS.",
                "--prerelease", "--latest=false")

    def activate(self):
        self.gh("release", "edit", TAG, "--draft=false", "--prerelease", "--latest=false")

    def read(self, asset):
        return self.gh("api", f"{self.api}/assets/{asset['id']}", "-H", "Accept: application/octet-stream")

    def upload(self, paths):
        self.gh("release", "upload", TAG, *paths)

    def rename(self, asset, name):
        self.gh("api", "-X", "PATCH", f"{self.api}/assets/{asset['id']}", "-f", f"name={name}")

    def remove(self, asset):
        self.gh("api", "-X", "DELETE", f"{self.api}/assets/{asset['id']}")


def promote(folder, hashes, channel):
    current = channel.current()
    if current is None:
        channel.create([folder / name for name in FILES])
        check_remote(channel.current(draft=True), hashes)
        channel.activate()
        check_remote(channel.current(), hashes)
        return

    check_versions(current, channel.read)
    # Upload under temporary names so an interrupted upload cannot delete a live file.
    batch = uuid.uuid4().hex
    prefix = f"next-{batch}-"
    changes = []
    try:
        with tempfile.TemporaryDirectory(dir=folder) as scratch:
            paths = [Path(scratch) / (prefix + name) for name in FILES]
            for name, path in zip(FILES, paths):
                os.link(folder / name, path)
            channel.upload(paths)
        staged = channel.current()
        check_remote(staged, hashes, prefix)
        # Compare IDs because ordinary update checks change download counts.
        if any(current.get(name, {}).get("id") != staged.get(name, {}).get("id") for name in FILES):
            raise ValueError("Launcher release changed during upload. Check the channel before retrying.")
        # All programs and checksum files precede every client-visible update pointer.
        for name in FILES:
            if name in current:
                channel.rename(current[name], f"previous-{batch}-{name}")
                changes.append((current[name], name))
            channel.rename(staged[prefix + name], name)
            changes.append((staged[prefix + name], prefix + name))
        check_remote(channel.current(), hashes)
    except Exception:
        for asset, old_name in reversed(changes):
            channel.rename(asset, old_name)
        remaining = channel.current()
        for name in FILES:
            if prefix + name in remaining:
                channel.remove(remaining[prefix + name])
        raise
    for name in FILES:
        if name in current:
            channel.remove(current[name])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--publish", action="store_true", help="Promote a verified set in the release workflow")
    args = parser.parse_args()
    hashes = verify(args.folder)
    print(f"Verified Halo Reloaded {VERSION} for Windows, Linux and macOS.")
    if args.publish:
        if (os.getenv("GITHUB_ACTIONS") != "true" or os.getenv("GITHUB_REPOSITORY") != REPO
                or os.getenv("GITHUB_EVENT_NAME") != "workflow_dispatch"):
            parser.error("Publish through the Halo Reloaded launcher workflow.")
        promote(args.folder, hashes, Channel())
        print(f"Published Halo Reloaded {VERSION} on all three platforms.")


if __name__ == "__main__":
    main()
