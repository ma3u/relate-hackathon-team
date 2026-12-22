#!/bin/bash
# Copyright (c) 2026 Sopra Steria SE and others
#
# This program and the accompanying materials are made available under the
# terms of the Apache License, Version 2.0 which is available at
# https://www.apache.org/licenses/LICENSE-2.0.
#
# SPDX-License-Identifier: Apache-2.0

# Xcode Cloud runs this after the clone and before the app build (the name and the
# place are Apple's). It runs the iPhone unit tests, which are a Swift package and
# so no test action of the app's scheme. A failure here fails the build.
set -euo pipefail

cd "$(dirname "${BASH_SOURCE[0]}")/.."

# The tests that count what Apple's text recognition reads do not block, as in ios.yml.
recogniser="$(sed -n "s/^ *RECOGNISER_TESTS: '\(.*\)'$/\1/p" ../../.github/workflows/ios.yml)"
[ -n "$recogniser" ] || { echo "RECOGNISER_TESTS not found in ios.yml" >&2; exit 1; }

Scripts/check-localization.sh
swift run AnalyteParity
swift test --skip "$recogniser"
