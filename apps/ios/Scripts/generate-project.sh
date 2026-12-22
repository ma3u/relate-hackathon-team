#!/usr/bin/env bash
# Copyright (c) 2026 Sopra Steria SE and others
#
# This program and the accompanying materials are made available under the
# terms of the Apache License, Version 2.0 which is available at
# https://www.apache.org/licenses/LICENSE-2.0.
#
# SPDX-License-Identifier: Apache-2.0

# Writes MeinBefund.xcodeproj from project.yml. The project is committed, because
# Xcode Cloud reads it from the repository. Use this instead of `xcodegen
# generate`: xcodegen writes the name of the checkout's folder into the project,
# so each worktree would get different files. This goes through a link that is
# always called relate-hackathon-team.
#
#   Scripts/generate-project.sh           # write it
#   Scripts/generate-project.sh --check   # exit 1 if the committed one is stale
set -euo pipefail

cd "$(dirname "${BASH_SOURCE[0]}")/.."
command -v xcodegen >/dev/null || { echo "xcodegen not found: brew install xcodegen" >&2; exit 1; }

tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
ln -s "$(cd ../.. && pwd -P)" "$tmp/relate-hackathon-team"
app="$tmp/relate-hackathon-team/apps/ios"
xcodegen generate --quiet --spec "$app/project.yml" --project "$app"

if [ "${1:-}" = "--check" ]; then
  if [ -n "$(git status --porcelain -- MeinBefund.xcodeproj)" ]; then
    git --no-pager diff --stat -- MeinBefund.xcodeproj
    echo "MeinBefund.xcodeproj is not what project.yml gives: commit it" >&2
    exit 1
  fi
  echo "Xcode project is current"
fi
