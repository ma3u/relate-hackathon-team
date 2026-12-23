#!/usr/bin/env python3
# Copyright (c) 2026 Sopra Steria SE and others
#
# This program and the accompanying materials are made available under the
# terms of the Apache License, Version 2.0 which is available at
# https://www.apache.org/licenses/LICENSE-2.0.
#
# SPDX-License-Identifier: Apache-2.0

"""Build phase of the app: an App Store build carries no text of a TestFlight feature.

The compiler leaves the code out (MB_TEST_FEATURES in project.yml), but Localizable.strings is
copied whole. This writes the built files again, without the keys in test-feature-strings.txt when
MB_TEST_FEATURES is empty and with all of them otherwise, so switching variants in one build folder
is safe. check-localization.sh keeps the list right.
"""

import json
import os
import pathlib
import plistlib
import subprocess

root = pathlib.Path(os.environ["SRCROOT"])
app = pathlib.Path(os.environ["TARGET_BUILD_DIR"]) / os.environ["UNLOCALIZED_RESOURCES_FOLDER_PATH"]
listed = set(json.loads((root / "Scripts/test-feature-strings.json").read_text(encoding="utf-8")))
store = not os.environ.get("MB_TEST_FEATURES", "").strip()

for language in ("de", "en"):
    source = root / f"Sources/MeinBefund/{language}.lproj/Localizable.strings"
    xml = subprocess.run(
        ["/usr/bin/plutil", "-convert", "xml1", "-o", "-", str(source)], check=True, capture_output=True
    ).stdout
    texts = plistlib.loads(xml)
    kept = {k: v for k, v in texts.items() if not (store and k in listed)}
    built = app / f"{language}.lproj/Localizable.strings"
    built.write_bytes(plistlib.dumps(kept, fmt=plistlib.FMT_BINARY))
    print(f"{language}: {len(kept)} of {len(texts)} strings")
