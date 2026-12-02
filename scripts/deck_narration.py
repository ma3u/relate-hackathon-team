"""Speaks the presentation's narration: one MP3 per slide and language.

    .venv/bin/python scripts/deck_narration.py [--lang en|de] [--dry-run]

Reads docs/presentation/narration.json ({"en": [...], "de": [...]}, one line per
slide of docs/slides.html) and writes docs/presentation/audio/<lang>/NN.mp3 with
the language's own voice (VOICES below; ELEVENLABS_API_KEY in .env) and, for German,
a pronunciation dictionary for English names. A slide whose text, voice and
dictionary did not change is not sent again: audio/<lang>/texts.json keeps the
hash of what each file was made from. --dry-run counts the characters
it would send.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import shutil
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from demo_video import narrate  # noqa: E402  (same request, same cache)

ROOT = Path(__file__).resolve().parents[1]
DECK = ROOT / "docs" / "presentation"
# Matthias's own cloned voices in ElevenLabs (My Voices), one per language.
VOICES = {
    "en": "IlX9677hKhSVAB91Cjz8",  # Matthias English (new)
    "de": "hOBvVgglXT4Q7i7n4fYL",  # Matthias German (new)
}
# English names and standards spoken in English inside German narration
# (scripts/pronunciation_dictionary.py uploads the rules and records the version).
DICTIONARIES = {"de": DECK / "pronunciation-de.json"}


def locators(lang: str) -> list[dict]:
    path = DICTIONARIES.get(lang)
    if not path:
        return []
    spec = json.loads(path.read_text(encoding="utf-8"))
    return [{"pronunciation_dictionary_id": spec["dictionary_id"], "version_id": spec["version_id"]}]


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--lang", choices=["en", "de"], action="append")
    ap.add_argument("--dry-run", action="store_true")
    args = ap.parse_args()
    texts = json.loads((DECK / "narration.json").read_text(encoding="utf-8"))
    cache = ROOT / ".cache" / "deck-narration"
    cache.mkdir(parents=True, exist_ok=True)
    for lang in args.lang or ["en", "de"]:
        out = DECK / "audio" / lang
        out.mkdir(parents=True, exist_ok=True)
        made_path = out / "texts.json"
        made = json.loads(made_path.read_text()) if made_path.exists() else {}
        dicts = locators(lang)
        made_from = VOICES[lang] + (f"\n{json.dumps(dicts)}" if dicts else "")
        todo = []
        for i, text in enumerate(texts[lang], 1):
            name = f"{i:02}.mp3"
            digest = hashlib.sha256(f"{made_from}\n{text}".encode()).hexdigest()
            if made.get(name) != digest or not (out / name).exists():
                todo.append((name, text, digest))
        chars = sum(len(t) for _, t, _ in todo)
        print(f"{lang}: {len(todo)} of {len(texts[lang])} slides to speak, {chars} characters")
        if args.dry_run:
            continue
        for name, text, digest in todo:
            mp3 = narrate(text, cache, voice=True, voice_id=VOICES[lang], dictionaries=dicts or None)
            shutil.copyfile(mp3, out / name)
            made[name] = digest
            made_path.write_text(json.dumps(made, indent=2, sort_keys=True) + "\n")
            print(f"  {name}")


if __name__ == "__main__":
    main()
