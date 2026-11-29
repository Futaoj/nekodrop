# SPDX-License-Identifier: GPL-2.0-only
"""Apply the radio-rtl patch series to a staged copy."""
from pathlib import Path
import subprocess
import sys

if len(sys.argv) != 2:
    sys.exit(f"Usage: {Path(__file__).name} <staged-source>")
subprocess.run([sys.executable, "-I", str(Path(__file__).with_name("apply-series.py")),
                "radio-rtl", sys.argv[1]], check=True)
