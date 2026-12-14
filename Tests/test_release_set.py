"""Offline release checks. No GitHub connection, binaries or credentials required."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import release_set as release


class FakeChannel:
    def __init__(self, first=False):
        self.assets = None if first else {}
        self.draft = False
        self.names = []
        self.uploaded = 0
        self.fail_on = None
        self.corrupt = False

    def current(self, *, draft=False):
        assert draft == self.draft
        return None if self.assets is None else {name: dict(asset) for name, asset in self.assets.items()}

    def create(self, paths):
        assert self.assets is None
        self.assets = {}
        self.draft = True
        self.upload(paths)

    def activate(self):
        assert self.draft
        self.draft = False

    def upload(self, paths):
        for path in paths:
            assert path.name not in self.assets
            self.uploaded += 1
            self.assets[path.name] = dict(id=self.uploaded, state="uploaded", size=path.stat().st_size,
                                          digest="sha256:" + release.digest(path), content=path.read_bytes())
        if self.corrupt:
            self.assets[paths[0].name]["digest"] = "sha256:" + "0" * 64

    def read(self, asset):
        self.assets[next(k for k, v in self.assets.items() if v["id"] == asset["id"])]["download_count"] = 3
        return asset["content"].decode("ascii")

    def remove(self, asset):
        key = next(k for k, v in self.assets.items() if v["id"] == asset["id"])
        return self.assets.pop(key)

    def rename(self, asset, name):
        assert name not in self.assets
        if name == self.fail_on:
            self.fail_on = None
            raise OSError("interrupted rename")
        self.assets[name] = self.remove(asset)
        if name in release.FILES:
            self.names.append(name)


class ReleaseSetTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.channel = FakeChannel()
        self.write("0.0.1")
        self.channel.upload([self.root / name for name in release.FILES])
        self.write(release.VERSION)
        self.hashes = release.verify(self.root)

    def write(self, version):
        for name in release.PACKAGES:
            data = (version + " " + name).encode()
            sha = hashlib.sha256(data).hexdigest()
            (self.root / name).write_bytes(data)
            (self.root / (name + ".sha256")).write_bytes(f"{sha}  {name}\n".encode())
            (self.root / (name + ".update")).write_bytes(f"{version} {len(data)} {sha}\n".encode())

    def promote(self):
        release.promote(self.root, self.hashes, self.channel)

    def live(self):
        return {name: self.channel.assets[name]["id"] for name in release.FILES}

    def test_incomplete_sets(self):
        for name in release.FILES:
            path = self.root / name
            data = path.read_bytes()
            with self.subTest(missing=name):
                path.unlink()
                with self.assertRaises(ValueError):
                    release.verify(self.root)
            with self.subTest(damaged=name):
                path.write_bytes(b"x" + data[1:])
                with self.assertRaises(ValueError):
                    release.verify(self.root)
            path.write_bytes(data)

    def test_wrong_version_with_correct_hash(self):
        path = self.root / "HaloReloaded.dmg.update"
        path.write_bytes(b"0.0.1 " + path.read_bytes().split(b" ", 1)[1])
        with self.assertRaises(ValueError):
            release.verify(self.root)

    def test_first_release_has_all_nine_assets(self):
        self.channel = FakeChannel(first=True)
        self.promote()
        self.assertFalse(self.channel.draft)
        self.assertEqual(set(self.channel.assets), set(release.FILES))
        release.check_remote(self.channel.assets, self.hashes)

    def test_bad_first_upload_stays_private(self):
        self.channel = FakeChannel(first=True)
        self.channel.corrupt = True
        with self.assertRaises(ValueError):
            self.promote()
        self.assertTrue(self.channel.draft)

    def test_migrate_partial_channel_and_keep_unrelated_files(self):
        self.channel.assets.pop("HaloReloaded.dmg.update")
        self.channel.assets["notes.txt"] = {"id": -1}
        self.promote()
        self.assertEqual(self.channel.names, list(release.FILES))
        self.assertEqual(self.channel.names[-3:], list(release.POINTERS))
        self.assertEqual(set(self.channel.assets), {*release.FILES, "notes.txt"})
        release.check_remote(self.channel.assets, self.hashes)

    def test_all_live_versions_checked_before_upload(self):
        for version in (release.VERSION, "99999.0.0", "bad"):
            self.channel.assets[release.POINTERS[-1]]["content"] = (version + " 32 " + "a" * 64).encode()
            with self.assertRaises(ValueError):
                self.promote()
            self.assertEqual(self.channel.uploaded, 9)

    def test_damage_in_transit_preserves_live_assets(self):
        self.channel.corrupt = True
        before = self.live()
        with self.assertRaises(ValueError):
            self.promote()
        self.assertEqual(self.live(), before)
        self.assertEqual(set(self.channel.assets), set(release.FILES))

    def test_rollback_after_each_interruption(self):
        before = self.live()
        for name in release.FILES:
            self.channel.fail_on = name
            with self.subTest(name=name), self.assertRaises(OSError):
                self.promote()
            self.assertEqual(self.live(), before)
            self.assertEqual(set(self.channel.assets), set(release.FILES))

    def test_refuse_unrelated_or_immutable_release(self):
        for change in (dict(tag_name="v3.0.0"), dict(draft=True), dict(immutable=True), dict(prerelease=False)):
            fields = dict(tag_name=release.TAG, draft=False, prerelease=True, assets=[])
            fields.update(change)
            with patch.object(release.Channel, "gh", return_value=json.dumps(fields)), self.assertRaises(ValueError):
                release.Channel().current()

    def test_first_release_requires_a_real_404(self):
        for status in ("404", "403", "500"):
            error = subprocess.CalledProcessError(1, ["gh"], output=json.dumps({"status": status}))
            with patch.object(release.Channel, "gh", side_effect=error):
                if status == "404":
                    self.assertIsNone(release.Channel().current())
                else:
                    with self.assertRaises(subprocess.CalledProcessError):
                        release.Channel().current()

    def test_cli_first_release_checks_draft_before_activation(self):
        missing = subprocess.CalledProcessError(1, ["gh"], output='{"status":"404"}')
        assets = [dict(id=i, name=name, digest="sha256:" + sha, state="uploaded")
                  for i, (name, sha) in enumerate(self.hashes.items())]
        draft = dict(tag_name=release.TAG, draft=True, prerelease=True, assets=assets)
        responses = [missing, "draft", "77\n", json.dumps(draft), "published",
                     json.dumps(dict(draft, draft=False))]
        with patch.dict(os.environ, GITHUB_SHA="a" * 40), \
             patch.object(release.Channel, "gh", side_effect=responses) as gh:
            release.promote(self.root, self.hashes, release.Channel())
        calls = [call.args for call in gh.call_args_list]
        self.assertIn("--draft", calls[1])
        self.assertIn("--prerelease", calls[1])
        self.assertIn("--latest=false", calls[1])
        self.assertEqual([item.name for item in calls[1] if isinstance(item, Path)], list(release.FILES))
        self.assertEqual(calls[3], ("api", release.Channel.api + "/77"))
        self.assertEqual(calls[4], ("release", "edit", release.TAG, "--draft=false", "--prerelease", "--latest=false"))

    def test_local_verification_never_runs_gh(self):
        with patch.object(sys, "argv", ["release_set.py", str(self.root)]), \
             patch.object(subprocess, "check_output") as gh, patch("builtins.print"):
            release.main()
            gh.assert_not_called()


if __name__ == "__main__":
    unittest.main()
