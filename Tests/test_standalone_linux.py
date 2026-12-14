"""Exercise both AppRun handoffs without a network, user library, game or desktop."""
import argparse
import hashlib
import os
from pathlib import Path
import subprocess
import tempfile

PROJECTS = Path(__file__).resolve().parents[2]
BASH = os.environ.get("BASH_EXE", r"C:\Program Files\Git\bin\bash.exe" if os.name == "nt" else "bash")
BUNDLE = b"""#!/usr/bin/env bash
set -eu
if [[ $1 == --check-package ]]; then
  echo check >> "$HOME/events"
  [[ "$2" == '1.1.0' && "$CASE" != 'bad-package' ]]
  exit
fi
[[ $# == 3 && "$1" == --upgrade-from && "$2" == "$GAME" && "$3" == "$EXPECTED" ]]
[[ -z "${APPIMAGE:-}" && -z "${APPDIR:-}" ]]
if [[ "$GAME" == odst ]]; then
  [[ "$ODST_DATA" == "$HOME/Save data" && "$ODST_PROFILES" == "$HOME/My profiles" ]]
else
  [[ "$HALO3_DATA" == "$HOME/Save data" ]]
fi
echo imported >> "$HOME/events"
"""
CURL = """#!/usr/bin/env bash
set -eu
base='https://github.com/madebyjordan/halo-reloaded-launcher/releases/download/halo-reloaded/HaloReloaded-Linux-x86_64.run'
case "${!#}" in
    "$base.update") echo pointer >> "$HOME/events"; cat "$HOME/pointer" ;;
    "$base")
        echo download >> "$HOME/events"
        while [[ "$1" != --output ]]; do shift; done
        cp "$HOME/bundle" "$2"
        if [[ "$CASE" == corrupt ]]; then printf X | dd of="$2" bs=1 count=1 conv=notrunc 2>/dev/null; fi
        if [[ "$CASE" == interrupted ]]; then exit 9; fi
        ;;
    *) exit 88 ;;
esac
"""
DRIVER = """
set -eu
export HOME="$PWD" XDG_DATA_HOME="$PWD/App data" PATH="$PWD/tools:$PATH"
export APPIMAGE="$PWD/$IMAGE" EXPECTED="$PWD/$IMAGE" APPDIR="$PWD"
unset RECOMPLAUNCHER RECOMPLAUNCHER_DATA FLATPAK_ID
if [[ $CASE == managed ]]; then export RECOMPLAUNCHER=1; fi
if [[ $CASE == direct ]]; then exec ./AppRun --play --no-update; fi
if [[ $CASE == extracted ]]; then unset APPIMAGE APPDIR; export EXPECTED="$PWD/AppRun"; fi
if [[ $GAME == odst ]]; then exec ./AppRun --upgrade-reloaded "$PWD/Save data" "$PWD/My profiles"; fi
exec ./AppRun --upgrade-reloaded "$PWD/Save data"
"""


def write(path, content, execute=False):
    path.parent.mkdir(exist_ok=True, parents=True)
    path.write_bytes(content if isinstance(content, bytes) else content.encode())
    if execute:
        path.chmod(0o700)


def check(base, game, image, launcher, case):
    with tempfile.TemporaryDirectory(prefix="Halo & ODST ") as folder:
        root = Path(folder)
        script = (base / "port/packaging/AppRun").read_bytes()
        assert script.startswith(b"#!/usr/bin/env bash\n") and b"\r" not in script, "AppRun needs Linux line endings"
        write(root / "AppRun", script, True)
        write(root / "tools/curl", CURL, True)
        write(root / image, "#!/bin/sh\nexit 77\n", True)
        write(root / "usr/bin" / launcher, '#!/bin/sh\necho direct >> "$HOME/events"\n', True)
        write(root / "bundle", BUNDLE)
        pointer = f"1.1.0 {len(BUNDLE)} {hashlib.sha256(BUNDLE).hexdigest()}\n"
        if case == "malformed":
            pointer += "untrusted\n"
        elif case == "old":
            pointer = pointer.replace("1.1.0", "1.0.0")
        elif case == "oversize":
            pointer = pointer.replace(f" {len(BUNDLE)} ", " 167772161 ")
        write(root / "pointer", pointer)
        app = root / "App data/halo-reloaded/launcher"
        if case == "installed":
            write(app / "HaloReloaded", BUNDLE, True)
            write(app / ".halo-reloaded", "Halo Reloaded launcher 1")
            write(app / ".launcher-version", "1.2.0")
        result = subprocess.run([BASH, "--noprofile", "--norc", "-c", DRIVER], cwd=root, timeout=15,
                                env=dict(os.environ, CASE=case, IMAGE=image, GAME=game), capture_output=True, text=True)
        events = (root / "events").read_text().splitlines() if (root / "events").exists() else []
        expected = {
            "accept": ["pointer", "download", "check", "imported"],
            "extracted": ["pointer", "download", "check", "imported"],
            "installed": ["imported"], "direct": ["direct"], "managed": [],
            "corrupt": ["pointer", "download"], "interrupted": ["pointer", "download"],
            "bad-package": ["pointer", "download", "check"],
        }.get(case, ["pointer"])
        success = case in ("accept", "extracted", "installed", "direct")
        assert events == expected and (result.returncode == 0) == success, (game, case, events, result)
        assert not list(app.parent.glob(".upgrade.*")), (game, case, "temporary download left behind")


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    halo3 = PROJECTS / "halo-3-reloaded"
    cli.add_argument("--halo3", type=Path, default=halo3 if halo3.exists() else PROJECTS / "halo-3")
    cli.add_argument("--odst", type=Path, default=PROJECTS / "odst-reloaded")
    args = cli.parse_args()
    for project, name, appimage, binary in [
        (args.halo3, "halo3", "Halo3-x86_64.AppImage", "halo3-launcher"),
        (args.odst, "odst", "Halo3ODST-x86_64.AppImage", "halo3-odst-launcher"),
    ]:
        for scenario in ("accept", "extracted", "installed", "direct", "managed", "malformed",
                         "oversize", "old", "corrupt", "interrupted", "bad-package"):
            check(project, name, appimage, binary, scenario)
        print(f"{name} passed 11 offline AppRun upgrade scenarios")
