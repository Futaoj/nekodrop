# SPDX-License-Identifier: GPL-2.0-only
"""Export pinned Git objects into an isolated, reproducible build directory."""
from pathlib import Path
import argparse
import shutil
import subprocess
import tempfile
import zipfile

repo = Path(__file__).resolve().parents[1]
win = repo / "third_party" / "winawdl"
owl = win / "upstream" / "owl"
win_rev = "0db7031589dc2bca03c0893db341176376962047"
sources = {
    "awdl": [(win, win_rev + ":awdl", "awdl"),
             (win, win_rev + ":radio", "radio"),
             (owl, "da255a70f221784c836d943dd3f243bc798f223b", "upstream/owl"),
             (owl / "radiotap", "94984dd829a605a2d7af55241145c159607f3b30", "upstream/owl/radiotap")],
    "appleid": [(repo / "third_party" / "WirDrop", "7c5308ca7fb9ee3d375e4c4ca93f7f9d6a7542a6", ".")],
    "rtl": [(win, win_rev + ":radio", "radio"),
            (win, win_rev + ":deps", "deps"),
            (win / "upstream" / "devourer", "8d936de2a3805ce126e5236349afe40e645aaf9b",
             "upstream/devourer")],
    "engine": [(win, win_rev + ":airdrop", ".")],
}
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("component", choices=sources)
args = parser.parse_args()
parent = repo / "build" / "upstream-src"
dest = parent / args.component
if parent.resolve() != parent or dest.resolve() != dest:
    parser.error("staging path traverses a reparse point")
marker = dest / ".nekodrop-build-copy"
if dest.exists():
    if not marker.is_file():
        parser.error(f"existing directory is not a generated build copy: {dest}")
    shutil.rmtree(dest)
dest.mkdir(parents=True)
marker.touch()
with tempfile.TemporaryDirectory() as tmp:
    archive = Path(tmp) / "source.zip"
    for upstream, revision, subdir in sources[args.component]:
        subprocess.run(["git", "-c", "core.autocrlf=false", "-C", str(upstream), "archive",
                        "-o", str(archive), revision], check=True)
        with zipfile.ZipFile(archive) as source:
            source.extractall(dest / subdir)
print(dest)
