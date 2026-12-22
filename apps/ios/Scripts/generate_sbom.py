#!/usr/bin/env python3
# Copyright (c) 2026 Sopra Steria SE and others
#
# This program and the accompanying materials are made available under the
# terms of the Apache License, Version 2.0 which is available at
# https://www.apache.org/licenses/LICENSE-2.0.
#
# SPDX-License-Identifier: Apache-2.0

"""CycloneDX bill of materials for the Klarbefund iPhone app.

What the app contains besides its own code: the HealthGraph package of this
repository, Relate (the graph database HealthGraph is built on) and the
3d-force-graph library of the 3D view. Everything else it links is an Apple
framework, listed from the import statements in the sources. The script stops
at a Swift package it does not know, so a new dependency cannot stay out of
the bill (BSI TR-03161 O.TrdP).

    Scripts/generate_sbom.py            # write sbom/klarbefund-ios.cdx.json
    Scripts/generate_sbom.py --check    # fail if the committed one is stale (CI)
"""
from __future__ import annotations

import json
import re
import sys
from pathlib import Path

APP = Path(__file__).resolve().parent.parent
REPO = APP.parent.parent
OUT = APP / "sbom" / "klarbefund-ios.cdx.json"
IMPORT = re.compile(r"^\s*import\s+([A-Za-z_][A-Za-z0-9_]*)", re.M)
OWN = {"Shared", "MeinBefund", "HealthGraph"}


def match(pattern: str, text: str, what: str) -> str:
    found = re.search(pattern, text, re.M | re.S)
    if not found:
        sys.exit(f"cannot read {what}")
    return found.group(1)


def packages() -> list[dict]:
    """The third-party parts, read from the files that declare them."""
    if ".package(" in (APP / "Package.swift").read_text(encoding="utf-8"):
        sys.exit("apps/ios/Package.swift declares a package this generator does not know")
    project = (APP / "project.yml").read_text(encoding="utf-8")
    block = match(r"^packages:\n(.*?)^targets:", project, "the packages in project.yml")
    block = re.sub(r"^\s*#.*\n", "", block, flags=re.M)
    if block.split() != ["HealthGraph:", "path:", "../.."]:
        sys.exit("project.yml declares a package this generator does not know")
    root = (REPO / "Package.swift").read_text(encoding="utf-8")
    declared = re.findall(r'\.package\(\s*url:\s*"([^"]+)"', root)
    if declared != ["https://github.com/relatedb/relate"] or root.count(".package(") != 1:
        sys.exit("Package.swift declares a package this generator does not know")
    relate = match(r'\.upToNextMinor\(from:\s*"([0-9.]+)"\)', root, "Relate's version")
    page = (REPO / "scripts" / "vendor" / "3d-force-graph.min.js").read_text(encoding="utf-8")[:200]
    force_graph = match(r"Version ([0-9.]+) 3d-force-graph", page, "3d-force-graph's version")
    return [
        {
            "type": "library", "name": "HealthGraph", "scope": "required",
            "description": "The health graph library at the root of this repository, same commit as the app",
        },
        {
            "type": "library", "name": "relate", "version": relate, "scope": "required",
            "description": "Embedded graph database under HealthGraph; the version is the lowest allowed, "
                           "a build takes the newest patch of the same minor version",
            "externalReferences": [{"type": "vcs", "url": "https://github.com/relatedb/relate"}],
        },
        {
            "type": "library", "name": "3d-force-graph", "version": force_graph, "scope": "required",
            "purl": f"pkg:npm/3d-force-graph@{force_graph}",
            "licenses": [{"license": {"id": "MIT"}}],
            "description": "The 3D view's library, three.js inside; bundled, never loaded from the network",
        },
    ]


def bill() -> str:
    frameworks: dict[str, set[str]] = {}
    for source in sorted((APP / "Sources").rglob("*.swift")):
        for name in IMPORT.findall(source.read_text(encoding="utf-8")):
            if name not in OWN:
                frameworks.setdefault(name, set()).add(str(source.relative_to(APP)))
    apple = [
        {
            "type": "framework",
            "name": name,
            "supplier": {"name": "Apple Inc."},
            "description": "Apple system framework, shipped with iOS; not bundled with the app",
            "scope": "required",
            "properties": [{"name": "klarbefund:imported-by", "value": f} for f in sorted(files)],
        }
        for name, files in sorted(frameworks.items())
    ]
    project = (APP / "project.yml").read_text(encoding="utf-8")
    bom = {
        "bomFormat": "CycloneDX",
        "specVersion": "1.5",
        "version": 1,
        "metadata": {
            "component": {
                "type": "application",
                "name": "Klarbefund",
                "version": match(r'MARKETING_VERSION:\s*"?([0-9.]+)', project, "the version"),
                "description": "iPhone lab-report scanner, apps/ios",
                "properties": [
                    {"name": "klarbefund:build",
                     "value": match(r'CURRENT_PROJECT_VERSION:\s*"?([0-9]+)', project, "the build")},
                ],
            },
        },
        "components": packages() + apple,
    }
    return json.dumps(bom, indent=2, sort_keys=True) + "\n"


def main() -> None:
    text = bill()
    if "--check" in sys.argv[1:]:
        if not OUT.exists() or OUT.read_text(encoding="utf-8") != text:
            sys.exit("stale: apps/ios/sbom/klarbefund-ios.cdx.json (run apps/ios/Scripts/generate_sbom.py)")
        print("bill of materials is current")
        return
    OUT.parent.mkdir(exist_ok=True)
    OUT.write_text(text, encoding="utf-8")
    print(f"wrote {OUT.relative_to(REPO)}")


if __name__ == "__main__":
    main()
