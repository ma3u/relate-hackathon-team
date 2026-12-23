#!/bin/bash
# Copyright (c) 2026 Sopra Steria SE and others
#
# This program and the accompanying materials are made available under the
# terms of the Apache License, Version 2.0 which is available at
# https://www.apache.org/licenses/LICENSE-2.0.
#
# SPDX-License-Identifier: Apache-2.0

# Fails when a user-visible string has no German, or when a German sentence has
# been left in the English base.
#
# Both have happened. The camera permission prompt, the first thing a person
# sees, was written in German and shipped that way to every English phone,
# because nothing checked. `xcodebuild -exportLocalizations` is the same
# extractor Xcode's own editor uses, so it sees SwiftUI `Text` literals and
# `INFOPLIST_KEY_*` values that no grep of the sources would find.
#
# It runs for both variants of the app: the TestFlight one, and the App Store
# one, which lacks the test features and has a few sentences of its own. The
# strings only the first one uses are listed in test-feature-strings.json, and
# store-strings.py leaves them out of an App Store build. After adding or
# removing one:
#
#   Scripts/check-localization.sh --write
set -euo pipefail

cd "$(dirname "$0")/.."
out="$(mktemp -d)"
trap 'rm -rf "$out"' EXIT

export_strings() {  # folder, then build settings
  local folder="$out/$1"; shift
  mkdir -p "$folder"
  xcodebuild -project MeinBefund.xcodeproj -exportLocalizations \
    -localizationPath "$folder" -exportLanguage de "$@" >"$folder/log" 2>&1 ||
    { cat "$folder/log"; echo "export failed"; exit 1; }
}
export_strings testflight
export_strings store MB_TEST_FEATURES= MB_HOSTED_SERVICE=

python3 - "$out" "${1:-}" <<'PY'
import glob, json, pathlib, re, sys, xml.etree.ElementTree as ET

ns = "{urn:oasis:names:tc:xliff:document:1.2}"

# Strings that are the same in both languages, or are not prose at all.
# Listed one by one rather than pattern-matched: a new untranslated sentence
# should fail the check, not slip through a clever regex.
same_in_both = {
    "Shared", "MeinBefund", "Klarbefund", "Anthropic", "Azure OpenAI", "OK", "·",
    "LOINC %@", "Ref. %@", "%@ · %@", "%@%@ %@", "%@  %@ %@", "%@ %@ · %@", "%@ %@, %@", "%@ %lld",
    "%@ %@ · LOINC %@", "https://<name>.openai.azure.com",
    "%@: %@", "Optimal", "Optimal %@ · %@",
    # Export to my Mac (Relate): the same words in German.
    "Mac", "Graph",
    # Analyte names and abbreviations a German report prints exactly as the
    # English one does. Listed rather than pattern-matched, so a new sentence
    # still has to be translated.
    "ALT (GPT)", "AST (GOT)", "Apolipoprotein A1", "Apolipoprotein B", "CRP",
    "Ferritin", "Gamma-GT", "HbA1c", "Lipoprotein(a)", "Vitamin B12",
    "Vitamin D (25-OH)", "eGFR", "hs-CRP", "BMI", "cm",
    # Unit symbols on the profile's measurement fields. Identical in German.
    "kg", "cm\u00b2",
    # Analyte names on the reference screen that German prints the same way.
    "NT-proBNP", "TSH", "LDH", "Amylase", "Calcium", "Magnesium", "MCV", "MCH", "MCHC",
    "RDW", "MPV", "Albumin", "IgG", "Tryptophan",
    # A measurement and its number, identical in both.
    "BMI %@",
    # Connect to EHDS (#473): the word German uses for the platform too.
    "Hub",
}

missing, german_in_base = set(), set()
used = {"testflight": set(), "store": set()}
# Words that do not occur in English, so their presence in a source string
# means the base language was written in German by mistake. Matched on word
# boundaries: "und" as a substring is inside "MeinBefund uses".
tells = re.compile(
    r"\b(und|oder|nicht|nur|werden|wird|Ihre|Ihren|Ihrem|Ihr|diesem|diese|keine"
    r"|nutzt|bleiben|verschluesselt|verschl\u00fcsselt|gesendet|Werte|Aufnahmen)\b"
)

for variant, keys in used.items():
    for f in glob.glob(f"{sys.argv[1]}/{variant}/de.xcloc/Localized Contents/**/*.xliff", recursive=True):
        for unit in ET.parse(f).getroot().iter(f"{ns}trans-unit"):
            src, tgt = unit.find(f"{ns}source"), unit.find(f"{ns}target")
            if src is None or not (src.text or ""):
                continue
            keys.add(src.text)
            if tells.search(src.text):
                german_in_base.add(src.text)
            translated = tgt is not None and (tgt.text or "").strip() and tgt.text != src.text
            if not translated and src.text not in same_in_both:
                missing.add(src.text)
    if len(keys) < 50:
        sys.exit(f"only {len(keys)} strings extracted: the export did not run properly")

for label, rows in (("no German translation", missing),
                    ("German left in the English base", german_in_base)):
    for row in sorted(rows):
        print(f"  {label}: {row[:90]}")

if missing or german_in_base:
    sys.exit(f"{len(missing) + len(german_in_base)} localisation problem(s)")

listed = pathlib.Path("Scripts/test-feature-strings.json")
only_test = sorted(used["testflight"] - used["store"])
if sys.argv[2] == "--write":
    listed.write_text(json.dumps(only_test, ensure_ascii=False, indent=1) + "\n", encoding="utf-8")
elif json.loads(listed.read_text(encoding="utf-8")) != only_test:
    sys.exit(f"{listed} is not what the two variants use: run Scripts/check-localization.sh --write")
print(f"localisation ok: {len(used['testflight'])} strings, {len(used['store'])} in an App Store build, "
      "every prose string has German")
PY
