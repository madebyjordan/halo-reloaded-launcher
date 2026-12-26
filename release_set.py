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
import time
import uuid

from publish import NAMES, VERSION

REPO = "madebyjordan/halo-reloaded-launcher"
TAG = "halo-reloaded"
LATEST = f"https://github.com/{REPO}/releases/latest"
FEED_TITLE = "Halo Reloaded automatic updates"
FEED_NOTES = (f"[Download the latest launcher and read the release notes]({LATEST}).\n\n"
              "Installed launchers use the files here to check for updates.")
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
        return subprocess.check_output(["gh", *args], encoding="utf-8", env=dict(os.environ, GH_REPO=REPO))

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
                "--title", FEED_TITLE, "--notes", FEED_NOTES,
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


def release_notes():
    base = f"https://github.com/{REPO}/releases/download/v{VERSION}"
    downloads = " · ".join(f"[{system}]({base}/{name})" for system, name in (
        ("Windows x64", NAMES["win-x64"]), ("macOS (Apple silicon and Intel)", "HaloReloaded.dmg"),
        ("Linux x86-64", NAMES["linux-x64"])))
    path = Path(__file__).parent / "releases" / f"{VERSION}.md"
    notes = path.read_text(encoding="utf-8").strip() if path.exists() else ""
    return f"**Download Halo Reloaded**\n\n{downloads}\n\n{notes}".strip()


def confirm(read):
    """GitHub's release list, tag and Latest can lag a successful write. Only retry reads."""
    for delay in (1, 2, 4, 8):
        try:
            return read()
        except (ValueError, subprocess.CalledProcessError):
            time.sleep(delay)
    return read()


class VersionedRelease:
    """Create one permanent, verified release per version. Never replace its files or move its tag."""

    def __init__(self, sha, gh):
        if not re.fullmatch("[0-9a-f]{40}", sha):
            raise ValueError("Expected a full launcher commit SHA.")
        self.sha = sha
        self.tag = f"v{VERSION}"
        self.gh = gh

    def lookup(self, *, required=False):
        # The public by-tag endpoint hides unpublished drafts. Find either kind so a
        # failed upload can resume without creating another release for this version.
        identifier = self.gh("api", "--paginate", f"{Channel.api}?per_page=100", "--jq",
                             f'.[] | select(.tag_name == "{self.tag}") | .id').strip()
        if not identifier:
            if required:
                raise ValueError(f"Cannot find the {self.tag} release.")
            return None
        if not identifier.isdecimal():
            raise ValueError(f"Expected a single release for {self.tag}.")
        result = json.loads(self.gh("api", f"{Channel.api}/{identifier}"))
        if (result["tag_name"] != self.tag or result["prerelease"] or
                result["target_commitish"] != self.sha):
            raise ValueError(f"Release {self.tag} does not match the tested revision.")
        return result

    def check_tag(self, published):
        refs = json.loads(self.gh("api", f"repos/{REPO}/git/matching-refs/tags/{self.tag}"))
        target = next((r["object"] for r in refs if r["ref"] == f"refs/tags/{self.tag}"), None)
        if target is None and not published:
            return
        if not target or target["type"] != "commit" or target["sha"] != self.sha:
            raise ValueError(f"Expected {self.tag} to point to {self.sha}.")

    def verify_assets(self, record, hashes):
        if not record or len(record["assets"]) != len(FILES):
            raise ValueError(f"Expected the complete asset set on {self.tag}.")
        check_remote({a["name"]: a for a in record["assets"]}, hashes)

    def stage(self, folder, hashes):
        record = self.lookup()
        self.check_tag(record is not None and not record["draft"])
        if record is None:
            self.gh("release", "create", self.tag, "--target", self.sha, "--draft",
                    "--title", f"Halo Reloaded {VERSION}", "--notes", release_notes())
            record = confirm(lambda: self.lookup(required=True))
            if not record["draft"]:
                raise ValueError(f"Cannot find the new {self.tag} draft.")
        existing = {a["name"]: a for a in record["assets"]}
        for name, asset in existing.items():
            if name not in hashes or asset["state"] != "uploaded" or asset["digest"] != "sha256:" + hashes[name]:
                raise ValueError(f"Conflicting file on {self.tag}: {name}")
        missing = [folder / name for name in FILES if name not in existing]
        if record["draft"] and missing:
            self.gh("release", "upload", self.tag, *missing)
            confirm(lambda: self.verify_assets(self.lookup(required=True), hashes))
        else:
            self.verify_assets(record, hashes)

    def publish(self, hashes):
        record = self.lookup(required=True)
        self.verify_assets(record, hashes)
        self.check_tag(not record["draft"])
        if record["draft"]:
            self.gh("release", "edit", self.tag, "--draft=false", "--latest")
        confirm(lambda: self.check_latest(record["id"], hashes))

    def check_latest(self, identifier, hashes):
        latest = json.loads(self.gh("api", f"{Channel.api}/latest"))
        if latest["id"] != identifier or latest["draft"] or latest["prerelease"]:
            raise ValueError(f"Expected {self.tag} to be the latest release.")
        self.check_tag(True)
        self.verify_assets(latest, hashes)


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


def publish(folder, hashes, channel, versioned):
    # If the feed has switched already, a retry can finish publishing the verified draft.
    current = channel.current()
    ready = current is not None and all(current.get(name, {}).get("digest") == "sha256:" + hashes[name]
                                        for name in FILES)
    if current is not None and not ready:
        check_versions(current, channel.read)
    versioned.stage(folder, hashes)
    if not ready:
        promote(folder, hashes, channel)
    check_remote(channel.current(), hashes)
    versioned.publish(hashes)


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
        publish(args.folder, hashes, Channel(), VersionedRelease(os.environ["GITHUB_SHA"], Channel.gh))
        print(f"Published Halo Reloaded {VERSION} on all three platforms.")


if __name__ == "__main__":
    main()
