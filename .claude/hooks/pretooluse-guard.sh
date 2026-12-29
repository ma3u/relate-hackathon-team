#!/usr/bin/env bash
# Copyright (c) 2026 Sopra Steria SE and others
#
# This program and the accompanying materials are made available under the
# terms of the Apache License, Version 2.0 which is available at
# https://www.apache.org/licenses/LICENSE-2.0.
#
# SPDX-License-Identifier: Apache-2.0

# The rules without exceptions, for shell commands: no signing keys or secrets,
# and no real health data in the conversation. Wired in .claude/settings.json.
# Exit 2 blocks the command and shows the reason to Claude.
set -euo pipefail

command="$(python3 -c '
import json, sys
print(json.load(sys.stdin).get("tool_input", {}).get("command", ""))')"

block() {
  echo "Blocked by .claude/hooks/pretooluse-guard.sh: $1" >&2
  exit 2
}

reads='(^|[^a-zA-Z0-9_])(cat|less|more|head|tail|grep|rg|sed|awk|cp|scp|base64|open|strings)[^|;&]*'

if grep -qE "${reads}(\.(pem|p8|p12|key|jks)|(^|[ /])\.env|id_rsa)([^a-zA-Z0-9_.]|$)" <<<"$command"; then
  block "this reads a signing key or a secret. A person does that step."
fi
# shellcheck disable=SC2016 # the text $HOME, as a command spells it
if grep -qE '(~|\$HOME|\$\{HOME\}|/Users/[^/ ]+)/RelateHealth' <<<"$command"; then
  block "RelateHealth holds the person's real health data. Use fixtures/ or examples/."
fi
exit 0
