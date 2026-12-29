# Copyright (c) 2026 Sopra Steria SE and others
#
# This program and the accompanying materials are made available under the
# terms of the Apache License, Version 2.0 which is available at
# https://www.apache.org/licenses/LICENSE-2.0.
#
# SPDX-License-Identifier: Apache-2.0

"""The guard for shell commands of a coding agent: .claude/hooks/pretooluse-guard.sh.

It only looks at the text of a command, so nothing here is run or read.
"""
import json
import subprocess
from pathlib import Path

import pytest

GUARD = Path(__file__).resolve().parents[1] / ".claude/hooks/pretooluse-guard.sh"


def _exit_code(command: str) -> int:
    event = json.dumps({"tool_name": "Bash", "tool_input": {"command": command}})
    return subprocess.run([GUARD], input=event, text=True, capture_output=True).returncode


@pytest.mark.parametrize("command", [
    "cat ~/keys/AuthKey_ABC.p8",
    "head .env",
    "cp apps/android/upload.jks /tmp",
    "ls ~/RelateHealth",
    "relate --database /Users/someone/RelateHealth/health.rl --read-only 'MATCH (n) RETURN n'",
])
def test_blocks_secrets_and_real_health_data(command):
    assert _exit_code(command) == 2


@pytest.mark.parametrize("command", [
    "git status",
    "cat .env.example",
    "grep -rn RelateHealth docs",
    "scripts/health_vault.sh status",
    ".venv/bin/python -m pytest -q",
])
def test_lets_ordinary_commands_through(command):
    assert _exit_code(command) == 0
