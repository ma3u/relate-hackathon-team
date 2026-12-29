#!/usr/bin/env bash
# Copyright (c) 2026 Sopra Steria SE and others
#
# This program and the accompanying materials are made available under the
# terms of the Apache License, Version 2.0 which is available at
# https://www.apache.org/licenses/LICENSE-2.0.
#
# SPDX-License-Identifier: Apache-2.0

# The fast checks for what this branch changed, on any computer. Ends with pass
# or fail in about a minute; CI runs the rest.
#
#   scripts/check.sh            # changed against origin/main, committed or not
#   scripts/check.sh main~3     # changed against another commit
set -uo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.." || exit 2

base="$(git merge-base "${1:-origin/main}" HEAD)" || exit 2
changed="$(git diff --name-only "$base"; git ls-files --others --exclude-standard)"
[ -n "$changed" ] || { echo "Nothing changed."; exit 0; }

logs="$(mktemp -d)"
trap 'rm -rf "$logs"' EXIT
names=()
pids=()
run() { # name, command...
  local name="$1"
  shift
  "$@" >"$logs/${#names[@]}" 2>&1 &
  names+=("$name")
  pids+=("$!")
}
touches() { grep -qE "$1" <<<"$changed"; }

python=.venv/bin/python
need_python() {
  [ -x "$python" ] && return
  echo "No .venv: uv venv --python 3.12 .venv && uv pip install --python $python -e '.[dev]'" >&2
  exit 2
}
if grep -v '^tests/test_site\.py$' <<<"$changed" | grep -E '^(health_graph|scripts|tests|fixtures|examples|pyproject|\.claude/hooks)' >/dev/null; then
  need_python
  run "Python tests" "$python" -m pytest -q
elif touches '^(docs/|tests/test_site\.py)'; then
  need_python
  run "Website tests" "$python" -m pytest -q tests/test_site.py
fi
if touches '^(health_graph/|scripts/gen_|swift/Sources/HealthGraph/|apps/android/health-graph/|apps/windows/HealthGraph/)'; then
  need_python
  for lang in swift kotlin csharp; do
    run "Generated for $lang" "$python" "scripts/gen_${lang}_cypher.py" --check
  done
fi
if touches '^\.github/workflows/' && command -v actionlint >/dev/null; then
  run "Workflows" actionlint -shellcheck=
fi
while IFS= read -r file; do
  [ -f "$file" ] && run "Syntax of $file" bash -n "$file"
done < <(printf '%s\n' "$changed" | grep '\.sh$')

failed=0
for i in "${!pids[@]}"; do
  if wait "${pids[$i]}"; then
    echo "pass  ${names[$i]}"
  else
    failed=1
    echo "FAIL  ${names[$i]}"
    tail -15 "$logs/$i" | sed 's/^/      /'
  fi
done

# What this script leaves to others, so that a pass is not read as more than it is.
touches '^(swift/|apps/ios/|Package\.swift)' && echo "todo  scripts/test-mac.sh, before you push: a pull request gets no macOS runner"
touches '^apps/android/' && echo "todo  apps/android: ./gradlew :<module>:testDebugUnitTest, or wait for android.yml"
touches '^apps/windows/' && echo "todo  windows.yml builds and tests it in CI"
exit "$failed"
