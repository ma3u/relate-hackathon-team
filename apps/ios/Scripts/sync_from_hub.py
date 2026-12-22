#!/usr/bin/env python3
# Copyright (c) 2026 Sopra Steria SE and others
#
# This program and the accompanying materials are made available under the
# terms of the Apache License, Version 2.0 which is available at
# https://www.apache.org/licenses/LICENSE-2.0.
#
# SPDX-License-Identifier: Apache-2.0

"""The files the EHDS Integration Hub generates for this app, kept in step.

The analyte dictionary, the reference ranges, the prompt text and the golden
FHIR bundles have one source each, TypeScript in the hub repository. The app
holds copies, at the hub commit named in hub-files.json. A copy that drifts
would code a value one way on the phone and another way in the hub.

    Scripts/sync_from_hub.py --check            # the copies are the pinned commit's (CI)
    Scripts/sync_from_hub.py --check --latest   # and hub main has nothing newer (before an upload)
    Scripts/sync_from_hub.py --update [REF]     # copy from REF (default main) and pin its commit

Needs the network; standard library only.
"""
import argparse
import json
import re
import sys
import urllib.error
import urllib.request
from pathlib import Path

APP = Path(__file__).resolve().parent.parent
MANIFEST = Path(__file__).resolve().parent / "hub-files.json"


def fetch(repo: str, ref: str, path: str) -> bytes:
    with urllib.request.urlopen(f"https://raw.githubusercontent.com/{repo}/{ref}/{path}", timeout=60) as r:
        return r.read()


def commit_of(repo: str, ref: str) -> str:
    request = urllib.request.Request(
        f"https://api.github.com/repos/{repo}/commits/{ref}", headers={"Accept": "application/vnd.github.sha"})
    with urllib.request.urlopen(request, timeout=60) as r:
        sha = r.read().decode().strip()
    if not re.fullmatch(r"[0-9a-f]{40}", sha):
        sys.exit(f"GitHub gave no commit for {ref}")
    return sha


def stale(manifest: dict, ref: str) -> list[str]:
    return [local for local, path in manifest["files"].items()
            if fetch(manifest["repository"], ref, path) != (APP / local).read_bytes()]


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--check", action="store_true")
    mode.add_argument("--update", nargs="?", const="main", metavar="REF")
    parser.add_argument("--latest", action="store_true", help="with --check: compare with hub main too")
    args = parser.parse_args()
    manifest = json.loads(MANIFEST.read_text())
    repo = manifest["repository"]

    if args.update:
        sha = commit_of(repo, args.update)
        # Everything is fetched before anything is written, so a failure leaves no mixture.
        new = {local: fetch(repo, sha, path) for local, path in manifest["files"].items()}
        for local, data in new.items():
            (APP / local).write_bytes(data)
        manifest["commit"] = sha
        MANIFEST.write_text(json.dumps(manifest, indent=2) + "\n")
        print(f"{len(new)} files from {repo}@{sha[:8]}")
        return 0

    for ref in [manifest["commit"]] + (["main"] if args.latest else []):
        try:
            different = stale(manifest, ref)
        except urllib.error.HTTPError as error:
            print(f"cannot read {error.url}: {error.code}", file=sys.stderr)
            return 2
        if different:
            print(f"differs from {repo}@{ref[:8]}: {', '.join(different)}", file=sys.stderr)
            print("A change belongs in the hub; then run Scripts/sync_from_hub.py --update.", file=sys.stderr)
            return 1
        print(f"{len(manifest['files'])} files match {repo}@{ref[:8]}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
