"""Prepare the exact same model files and notices as the Windows build."""
import csv
import hashlib
from pathlib import Path
import shutil
import subprocess
import sys

root = Path(__file__).resolve().parents[1]
resources = Path(sys.argv[1])
with (root / "models.csv").open(newline="", encoding="utf-8") as manifest:
    for row in csv.DictReader(manifest):
        source = root / "app" / row["path"]
        target = resources / row["path"]
        if source.is_file():
            shutil.copyfile(source, target)
        else:
            subprocess.run(["curl", "-fL", "--max-time", "900", "-o", str(target),
                            row["url"]], check=True)
        digest = hashlib.sha256()
        with target.open("rb") as stream:
            for chunk in iter(lambda: stream.read(1024 * 1024), b""):
                digest.update(chunk)
        if digest.hexdigest() != row["sha256"]:
            raise SystemExit(f"Checksum mismatch: {target.name}")
