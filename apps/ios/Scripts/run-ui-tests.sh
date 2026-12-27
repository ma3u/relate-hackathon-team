#!/usr/bin/env bash
# Copyright (c) 2026 Sopra Steria SE and others
#
# This program and the accompanying materials are made available under the
# terms of the Apache License, Version 2.0 which is available at
# https://www.apache.org/licenses/LICENSE-2.0.
#
# SPDX-License-Identifier: Apache-2.0

# Drives the app in a simulator, the way a person does.
#
# The unit suite checks what the app computes. This checks what it shows and
# what a tap does, which is where this project's last several defects lived
# and where none of them was reachable from a unit test.
#
#   Scripts/run-ui-tests.sh                       # the whole suite
#   Scripts/run-ui-tests.sh TrendsUITests         # one class
#   Scripts/run-ui-tests.sh TrendsUITests/testTappingAPointShowsItsMeasurement
#
#   SIMULATOR="iPhone 17 Pro"   which simulator to use
#   MB_TEST_FEATURES= MB_HOSTED_SERVICE= Scripts/run-ui-tests.sh
#                               the App Store variant, without the test features
set -euo pipefail

cd "$(dirname "$0")/.."

SIMULATOR="${SIMULATOR:-iPhone 17 Pro}"
only="${1:-}"

command -v xcodegen >/dev/null || { echo "xcodegen not found: brew install xcodegen"; exit 1; }
Scripts/generate-project.sh

args=(
  -project MeinBefund.xcodeproj
  -scheme MeinBefund
  -destination "platform=iOS Simulator,name=$SIMULATOR"
  # Ad-hoc signature: without one every Keychain call fails with -34018 and
  # the store cannot create its key, so every test would fail for a reason
  # that has nothing to do with what it checks.
  CODE_SIGN_IDENTITY=-
  CODE_SIGNING_REQUIRED=YES
)
# Set, even to nothing: passed on. Unset: the Debug configuration's own value.
[ -n "${MB_TEST_FEATURES+x}" ] && args+=("MB_TEST_FEATURES=$MB_TEST_FEATURES")
[ -n "${MB_HOSTED_SERVICE+x}" ] && args+=("MB_HOSTED_SERVICE=$MB_HOSTED_SERVICE")
[ -n "$only" ] && args+=(-only-testing:"MeinBefundUITests/$only")

echo "==> Running UI tests on $SIMULATOR"
set +e  # and no "|| true" after the pipe: it would overwrite PIPESTATUS
xcodebuild test "${args[@]}" 2>&1 | tee /tmp/mb-ui-tests.log |
  grep -E "Test Case .* (passed|failed)|Executed [0-9]+ test|error:|\*\* TEST"
status="${PIPESTATUS[0]}"
set -e

if [ "$status" -ne 0 ]; then
  echo
  echo "Failed. Full log: /tmp/mb-ui-tests.log"
  exit "$status"
fi
