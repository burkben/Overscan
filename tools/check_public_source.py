#!/usr/bin/env python3
"""Check tracked public source for accidental private/build files.

Reports filenames and issue categories only, never matched credential values.
This is a release tripwire, not a substitute for reviewing the export.
"""
import re
import subprocess
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
FORBIDDEN_SUFFIXES = {".tpk", ".wgt", ".pfx", ".p12", ".pem", ".key", ".dll", ".exe", ".pdb", ".log", ".heic"}
FORBIDDEN_PARTS = {".git", "bin", "obj", "dist", "dist-local", "__pycache__", ".venv", "spike"}
PATTERNS = {
    "private key": re.compile(rb"-----BEGIN (?:RSA |EC |OPENSSH |ENCRYPTED )?PRIVATE KEY-----"),
    "GitHub token": re.compile(rb"(?:gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{50,})"),
    "local home path": re.compile(rb"/(?:Users|home)/[A-Za-z0-9_.-]+/"),
    "Windows home path": re.compile(rb"[A-Za-z]:[\\/]+Users[\\/]+[^\\/\r\n\"']+"),
    "private repository link": re.compile(re.escape(("github.com/burkben/" + "TizenHueSync").encode())),
}


def issues(path, data):
    found = []
    if (path.suffix.lower() in FORBIDDEN_SUFFIXES or any(p in FORBIDDEN_PARTS for p in path.parts)
            or path.name in {"Secrets.cs", "hue.json", "hue-provisioning.json"}
            or path.name == ".env" or path.name.startswith(".env.")):
        found.append("private or generated file")
    for label, pattern in PATTERNS.items():
        if pattern.search(data):
            found.append(label)
    return found


def main():
    paths = subprocess.check_output(["git", "ls-files", "-z"], cwd=ROOT).decode().split("\0")
    failures = []
    count = 0
    for name in filter(None, paths):
        relative = Path(name)
        path = ROOT / relative
        count += 1
        if path.is_symlink() or not path.is_file():
            failures.append(name + ": missing file or symlink")
            continue
        failures.extend(name + ": " + issue for issue in issues(relative, path.read_bytes()))
    if failures:
        raise SystemExit("Public source check failed:\n" + "\n".join(failures))
    print(f"Public source check passed for {count} tracked files. Review content and provenance before publishing.")


if __name__ == "__main__":
    main()
