"""Uploads a pronunciation dictionary to ElevenLabs and records its id and version.

    .venv/bin/python scripts/pronunciation_dictionary.py docs/presentation/pronunciation-de.json

The JSON file is the source: {"name", "description", "dictionary_id", "version_id",
"rules": [{"string_to_replace", "alias"}]}. The first run creates the dictionary;
later runs replace its rules, so ElevenLabs makes a new version. Either way the
file gets the current dictionary_id and version_id, which deck_narration.py sends
with every German request (and folds into its cache key, so new rules re-speak).
Rules are aliases: eleven_multilingual_v2 does not take IPA phoneme rules.
"""
from __future__ import annotations

import json
import subprocess
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from demo_video import env  # noqa: E402

API = "https://api.elevenlabs.io/v1/pronunciation-dictionaries"


def call(method: str, url: str, body: dict) -> dict:
    # The key goes to curl on stdin (a config file), never on the command line.
    cfg = f'header = "xi-api-key: {env()["ELEVENLABS_API_KEY"]}"\nheader = "Content-Type: application/json"\n'
    res = subprocess.run(["curl", "-s", "-X", method, url, "-K", "-", "--data-binary", json.dumps(body),
                          "-w", "\n%{http_code}"], input=cfg, text=True, capture_output=True, check=True)
    text, _, code = res.stdout.rpartition("\n")
    if not code.startswith("2"):
        sys.exit(f"ElevenLabs answered {code}: {text[:400]}")
    return json.loads(text)


def main() -> None:
    path = Path(sys.argv[1])
    spec = json.loads(path.read_text(encoding="utf-8"))
    rules = [{"type": "alias", **r} for r in spec["rules"]]
    if spec.get("dictionary_id"):
        out = call("POST", f"{API}/{spec['dictionary_id']}/set-rules", {"rules": rules})
        spec["version_id"] = out.get("version_id") or out["latest_version_id"]
    else:
        out = call("POST", f"{API}/add-from-rules",
                   {"name": spec["name"], "description": spec.get("description", ""), "rules": rules})
        spec["dictionary_id"], spec["version_id"] = out["id"], out["version_id"]
    path.write_text(json.dumps(spec, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"{len(rules)} rules, dictionary {spec['dictionary_id']} version {spec['version_id']}")


if __name__ == "__main__":
    main()
