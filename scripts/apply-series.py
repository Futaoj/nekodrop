# SPDX-License-Identifier: GPL-2.0-only
"""Apply a pinned patch to a build copy using a disposable Git index."""
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile

scripts = Path(__file__).resolve().parent
name, target = sys.argv[1:]
target = Path(target).resolve(strict=True)
if target.is_relative_to(scripts.parent / "third_party") or target == scripts.parent:
    sys.exit("Pass a staged source directory under build or a temporary directory")
patch = scripts / "patches" / (name + ".patch")
paths = re.findall(r"^diff --git a/([^ ]+) b/", patch.read_text(encoding="utf-8"), re.MULTILINE)
with tempfile.TemporaryDirectory() as tmp:
    db = str(Path(tmp) / "index.git")
    subprocess.run(["git", "init", "--bare", "-q", db], check=True)
    git = ["git", "--git-dir", db, "--work-tree", str(target), "-c", "core.autocrlf=input",
           "-c", "core.safecrlf=false", "-c", "core.bare=false"]
    existing = [p for p in paths if (target / p).is_file()]
    subprocess.run(git + ["add", "-f", "--", *existing], cwd=target, check=True)
    reverse = subprocess.run(git + ["apply", "--reverse", "--check", "--ignore-space-change", str(patch)],
                             cwd=target, capture_output=True)
    if reverse.returncode:
        subprocess.run(git + ["apply", "--3way", "--ignore-space-change", "--whitespace=nowarn", str(patch)],
                       cwd=target, check=True)
if name == "engine":
    for module in (scripts / "engine").glob("*.py"):
        shutil.copyfile(module, target / module.name)
    shutil.copyfile(scripts.parent / "installer" / "nekodrop_identity.py", target / "nekodrop_identity.py")
if name == "awdl":
    shutil.copyfile(scripts.parent / "radio_common" / "radio_shm_abi.h", target / "awdl/win/radio_shm_abi.h")
