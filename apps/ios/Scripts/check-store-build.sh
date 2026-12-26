#!/usr/bin/env bash
# Copyright (c) 2026 Sopra Steria SE and others
#
# This program and the accompanying materials are made available under the
# terms of the Apache License, Version 2.0 which is available at
# https://www.apache.org/licenses/LICENSE-2.0.
#
# SPDX-License-Identifier: Apache-2.0

# Looks into a finished app and fails when something is in it that an App Store
# build must not have: the EHDS demo hub, the risk overview, the hosted analysis
# service or the link to the Mac beta. App Review Guideline 2.5.19 allows
# nothing hidden or dormant, in the binary either.
#
#   Scripts/check-store-build.sh path/to/MeinBefund.app
#
# https://ehds.mabu.red/fhir/... stays: those are the identifiers of this
# project's FHIR profiles in an export, not an address the app calls.
set -euo pipefail

app="${1:?usage: $0 path/to/MeinBefund.app}"
[ -f "$app/Info.plist" ] || { echo "$app is not an app" >&2; exit 2; }
found=0
fail() { echo "  in the app, but not allowed in an App Store build: $1" >&2; found=1; }

for file in graph3d.html 3d-force-graph.min.js; do
  [ ! -e "$app/$file" ] || fail "$file"
done

texts="$(mktemp)"
trap 'rm -f "$texts"' EXIT
# The binaries, their debug stubs, and the translations (compiled property lists).
while IFS= read -r -d '' file; do
  case "$file" in
    *.strings) plutil -convert xml1 -o - "$file" ;;
    *) if file -b "$file" | grep -q 'Mach-O'; then strings -a "$file"; fi ;;
  esac
done < <(find "$app" -type f -print0) >"$texts"
[ "$(wc -l <"$texts")" -gt 1000 ] || { echo "too little text read from $app: the check did not run properly" >&2; exit 2; }

while IFS= read -r phrase; do
  ! grep -qiF -- "$phrase" "$texts" || fail "\"$phrase\""
done <<'PHRASES'
EHDS demo hub
EHDS record
EHDS account
EHDS-Akte
EHDS-Konto
auth.ehds.mabu.red
api/patient/app
app-accounts
DCAppAttestService
klarbefund://connect
risk overview
Risikoübersicht
six health risks
sechs Gesundheitsrisiken
Graph3DPhoneView
AnamnesisPhoneView
DoctorLetterPhoneView
AnalysesView
Sync anamnesis and analyses
Anamnese und Analysen abgleichen
Klarbefund service (EU
testflight.apple.com
PHRASES

if codesign -d --entitlements - --xml "$app" 2>/dev/null | grep -q appattest; then fail "the App Attest entitlement"; fi

[ "$found" -eq 0 ] || exit 1
echo "    App Store build: no test features in it"
