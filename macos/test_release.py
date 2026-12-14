"""Portable tests for release metadata and the Mac release pipeline. No real builds."""
import contextlib
import hashlib
import io
import os
from pathlib import Path
import plistlib
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import release


class MacReleaseTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.base = Path(tmp.name)
        self.output = self.base / "output"

    def cli(self, *args):
        with patch.object(sys, "argv", ["release.py", *args, "--output", str(self.output)]), \
             patch.object(release.sys, "platform", "darwin"), \
             contextlib.redirect_stderr(io.StringIO()), contextlib.redirect_stdout(io.StringIO()):
            release.main()

    @staticmethod
    def launcher(args, folder, identity):
        (folder / release.DMG).write_bytes(b"local launcher")

    def test_notarize_requires_identity(self):
        with patch.dict(os.environ, {"SIGN_IDENTITY": "-"}), self.assertRaises(SystemExit):
            self.cli("--notarize")

    def test_sign_createdump_in_both_dotnet_runtimes(self):
        args = SimpleNamespace(dotnet="dotnet", offline=False)
        for cpu in release.ARCHES:
            with self.subTest(cpu=cpu), patch.object(release, "run") as commands:
                runtime = self.base / cpu
                runtime.mkdir()
                for name in (*release.RUNTIME_FILES, "HaloReloaded", "createdump"):
                    (runtime / name).write_bytes(b"test")
                release.publish_runtime(args, cpu, runtime, "test identity")
                self.assertFalse((runtime / "HaloReloaded").exists())
                for name in ("createdump", "libhostfxr.dylib"):
                    commands.assert_any_call("lipo", runtime / name, "-verify_arch", cpu)
                    commands.assert_any_call("codesign", "--force", "--sign", "test identity",
                                             "--timestamp", "--options", "runtime", runtime / name)
                self.assertFalse(any(c.args[0] == "codesign" and c.args[-1].suffix == ".dll"
                                     for c in commands.call_args_list))

    def test_no_overwrite(self):
        self.output.mkdir()
        image = self.output / release.DMG
        image.write_bytes(b"previous")
        with self.assertRaises(SystemExit):
            self.cli()
        self.assertEqual(image.read_bytes(), b"previous")

    def test_never_export_a_failed_image(self):
        with patch.object(release, "launcher_image", self.launcher), \
             patch.object(release, "verify_image", side_effect=ValueError("invalid image")):
            with self.assertRaisesRegex(ValueError, "invalid image"):
                self.cli()
        self.assertEqual(list(self.output.iterdir()), [])

    def test_hash_after_stapling(self):
        def staple(image):
            with image.open("ab") as stream:
                stream.write(b"stapled")

        with patch.dict(os.environ, {"SIGN_IDENTITY": "test"}), \
             patch.object(release, "launcher_image", self.launcher), patch.object(release, "notarize", staple), \
             patch.object(release, "verify_image") as verify:
            self.cli("--notarize")
        verify.assert_called_once()
        self.assertEqual(len(list(self.output.iterdir())), 3)
        app = self.output / release.DMG
        data = app.read_bytes()
        self.assertTrue(data.endswith(b"stapled"))
        digest = hashlib.sha256(data).hexdigest()
        self.assertEqual(app.with_suffix(".dmg.sha256").read_bytes(), f"{digest}  {app.name}\n".encode())
        self.assertEqual(app.with_suffix(".dmg.update").read_text(),
                         f"{release.version()} {app.stat().st_size} {release.digest(app)}\n")

    def test_universal_launcher_requires_both_runtimes_on_disk_image(self):
        app = self.base / "Halo Reloaded.app"
        info = dict(CFBundleIdentifier=release.LAUNCHER_ID, CFBundleExecutable="HaloReloaded",
                    CFBundleShortVersionString=release.version(), CFBundleVersion=release.version(),
                    CFBundlePackageType="APPL", LSMinimumSystemVersion="14.4")
        for cpu in release.ARCHES:
            runtime = app / "Contents/Resources/Runtime" / cpu
            runtime.mkdir(parents=True)
            for name in (*release.RUNTIME_FILES, "createdump"):
                (runtime / name).write_bytes(b"test")
        (app / "Contents/Info.plist").write_bytes(plistlib.dumps(info))
        with patch.object(release, "run") as commands:
            release.verify_bundle(app)
            # The hosted Xcode toolchain parses every trailing argument as a CPU.
            checks = [c.args for c in commands.call_args_list if c.args[0] == "lipo"]
            self.assertTrue(all(len(args) == 4 and args[2] == "-verify_arch" and args[3] in release.ARCHES
                                for args in checks))
            for cpu in release.ARCHES:
                commands.assert_any_call("lipo", app / "Contents/MacOS/HaloReloaded", "-verify_arch", cpu)
                runtime = app / "Contents/Resources/Runtime" / cpu
                commands.assert_any_call("lipo", runtime / "libhostfxr.dylib", "-verify_arch", cpu)
                commands.assert_any_call("lipo", runtime / "createdump", "-verify_arch", cpu)
                commands.assert_any_call("codesign", "--verify", "--strict", "--all-architectures",
                                         runtime / "createdump")
                skia = runtime / "libSkiaSharp.dylib"
                skia.write_bytes(b"")
                with self.assertRaisesRegex(ValueError, cpu):
                    release.verify_bundle(app)
                skia.write_bytes(b"test")

    def test_no_empty_or_oversize_pointer(self):
        image = self.base / release.DMG
        image.touch()
        with self.assertRaises(ValueError):
            release.write_metadata(image)
        with patch.object(Path, "stat") as stat:
            stat.return_value.st_size = 512 * 1024 * 1024 + 1
            with self.assertRaises(ValueError):
                release.write_metadata(image)
        self.assertFalse(image.with_suffix(".dmg.update").exists())


if __name__ == "__main__":
    unittest.main()
