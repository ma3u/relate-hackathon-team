#!/usr/bin/env bash
# Copyright (c) 2026 Sopra Steria SE and others
#
# This program and the accompanying materials are made available under the
# terms of the Apache License, Version 2.0 which is available at
# https://www.apache.org/licenses/LICENSE-2.0.
#
# SPDX-License-Identifier: Apache-2.0

# Every test that needs a Mac, on this Mac. Run it before you push a change to
# swift/ or apps/ios/: a pull request gets no macOS runner (swift.yml, ios.yml).
#
#   scripts/test-mac.sh         # Swift packages, iPhone unit tests, app build
#   scripts/test-mac.sh --ui    # and the iPhone UI tests in the simulator
#
# It runs all steps, also after one fails, and ends with a list for the pull
# request. The logs are in .build/test-mac/. The "Live" UI tests are left out:
# they use accounts on the real hub.
set -uo pipefail

cd "$(dirname "${BASH_SOURCE[0]}")/.."
root="$PWD"
logs="$root/.build/test-mac"
rm -rf "$logs" && mkdir -p "$logs"

ui=false
case "${1:-}" in
  "") ;;
  --ui) ui=true ;;
  *) echo "usage: scripts/test-mac.sh [--ui]" >&2; exit 2 ;;
esac

# Same tests as in ios.yml: how many rows Apple's text recognition reads differs
# between macOS versions, so they are reported there and do not block.
recogniser="$(sed -n "s/^ *RECOGNISER_TESTS: '\(.*\)'$/\1/p" .github/workflows/ios.yml)"
[ -n "$recogniser" ] || { echo "RECOGNISER_TESTS not found in ios.yml" >&2; exit 2; }

summary=()
failed=0
step() { # name, folder, command...
  local name="$1" dir="$2" log
  shift 2
  log="$logs/$(echo "$name" | tr -cs 'A-Za-z0-9' '-').log"
  echo "==> $name"
  if (cd "$dir" && "$@") >"$log" 2>&1; then
    summary+=("- [x] $name")
  else
    failed=1
    summary+=("- [ ] $name: FAILED")
    grep -aE 'recorded an issue|error:|failed' "$log" | head -5 | cut -c1-250
    echo "    log: $log"
  fi
}

# The ML-KEM tests probe the receivers with an OpenSSL 3.5+ client.
if [ -z "${OPENSSL:-}" ] && prefix="$(brew --prefix openssl@3 2>/dev/null)" && [ -x "$prefix/bin/openssl" ]; then
  export OPENSSL="$prefix/bin/openssl"
fi

ui_tests() {
  local class
  # By class, not by file: ReportUITests.swift holds two.
  for class in $(sed -n 's/^final class \([A-Za-z0-9]*\): XCTestCase.*/\1/p' Tests/UITests/*.swift); do
    # StoreBuildUITests is empty in this variant, which has the test features:
    # MB_TEST_FEATURES= apps/ios/Scripts/run-ui-tests.sh StoreBuildUITests
    case "$class" in Live*|StoreBuildUITests) continue ;; esac
    # A class name that matches nothing counts as success for xcodebuild.
    Scripts/run-ui-tests.sh "$class" >"$logs/ui-$class.log" 2>&1 &&
      grep -aqE 'Executed [1-9][0-9]* test' "$logs/ui-$class.log" ||
      { echo "$class failed"; return 1; }
  done
}

step "HealthGraph package" . swift test
step "Mac receiver" . swift test --package-path swift/mac
step "Hub files are the pinned commit's" apps/ios Scripts/sync_from_hub.py --check
step "Bill of materials" apps/ios Scripts/generate_sbom.py --check
step "English and German" apps/ios Scripts/check-localization.sh
step "Analyte parity" apps/ios swift run AnalyteParity
step "iPhone unit tests" apps/ios swift test --skip "$recogniser"
step "Xcode project is current" apps/ios Scripts/generate-project.sh --check
step "iPhone app build" apps/ios xcodebuild -project MeinBefund.xcodeproj -scheme MeinBefund \
  -sdk iphonesimulator -destination 'generic/platform=iOS Simulator' \
  -derivedDataPath "$root/.build/test-mac-dd" \
  CODE_SIGNING_ALLOWED=NO ARCHS=arm64 ONLY_ACTIVE_ARCH=YES build -quiet
if $ui; then step "iPhone UI tests" apps/ios ui_tests; fi

echo
echo "scripts/test-mac.sh on macOS $(sw_vers -productVersion), $(xcodebuild -version | head -1), commit $(git rev-parse --short HEAD)$(git diff --quiet HEAD || echo ' with local changes'):"
printf '%s\n' "${summary[@]}"
exit "$failed"
