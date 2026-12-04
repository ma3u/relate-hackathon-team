"""Speaks the presentation's narration: one MP3 per slide and language.

    .venv/bin/python scripts/deck_narration.py [--lang en|de] [--video] [--dry-run]

Reads docs/presentation/narration.json ({"en": [...], "de": [...]}, one line per
slide of docs/slides.html; a line is a string, or {"text", "voice", "lang"} for a slide
another speaker reads, in that speaker's language) and writes docs/presentation/audio/<lang>/NN.mp3 with
the language's own voice (VOICES below; ELEVENLABS_API_KEY in .env) and, for German,
a pronunciation dictionary for English names. A slide whose text, voice and
dictionary rules (those whose words it contains) did not change is not sent again:
audio/<lang>/texts.json keeps the hash of what each file was made from. --dry-run counts the characters
it would send. --video speaks the shorter lines of the two-minute video instead
(docs/presentation/video-narration.json, same shape) into .cache/deck-video/audio/<lang>/,
which scripts/deck_video.py plays while it records the deck. --site speaks the website's
narrated tour (docs/site/narration.json: one {"section", "title", "text", "voice"?} per section
of docs/index.html and docs/de/index.html) into docs/site/narration/<lang>/, with a
manifest.json that docs/site/site.js plays section by section.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import shutil
import subprocess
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
    "tarun": "lqzUITUyjThoL3PSrRV4",  # Tarun English: Windows and Android (cloned with his consent)
}
# Eleven v4 reads whole sentences more fluently than multilingual v2 (chosen by ear on
# 2026-12-04); the Creator plan allows 192 kbps.
MODEL = {"model": "eleven_v4", "quality": "mp3_44100_192"}
SETTINGS = {"stability": 0.5, "similarity_boost": 0.8}
# English names and standards spoken in English inside German narration
# (scripts/pronunciation_dictionary.py uploads the rules and records the version).
DICTIONARIES = {"de": DECK / "pronunciation-de.json"}
# The video's narration is not served with the deck, so it stays out of the repository.
VIDEO_AUDIO = ROOT / ".cache" / "deck-video" / "audio"
SITE = ROOT / "docs" / "site"
SPEAKERS = {"tarun": "Tarun"}  # the name the website shows; every other line is Matthias


def seconds(mp3: Path) -> float:
    out = subprocess.run(["ffprobe", "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", str(mp3)],
                         capture_output=True, text=True, check=True).stdout
    return round(float(out), 2)


def site_manifest(lang: str, items: list[dict], out: Path) -> None:
    """What the website's player needs per section: where to scroll, what to show, which file."""
    rows = [{"section": it["section"], "title": it["title"], "who": SPEAKERS.get(it.get("voice"), "Matthias"),
             "src": f"/site/narration/{lang}/{i:02}.mp3", "seconds": seconds(out / f"{i:02}.mp3")}
            for i, it in enumerate(items, 1)]
    (out / "manifest.json").write_text(json.dumps(rows, indent=1, ensure_ascii=False) + "\n")


def dictionary(lang: str) -> dict | None:
    path = DICTIONARIES.get(lang)
    return json.loads(path.read_text(encoding="utf-8")) if path else None


def locators(lang: str) -> list[dict]:
    spec = dictionary(lang)
    return [{"pronunciation_dictionary_id": spec["dictionary_id"], "version_id": spec["version_id"]}] if spec else []


def line(lang: str, item: str | dict) -> tuple[str, str, str]:
    """A slide's text, voice and spoken language: the deck language's own voice, or the
    speaker the line names (whose language picks the pronunciation dictionary)."""
    if isinstance(item, str):
        return item, VOICES[lang], lang
    return item["text"], VOICES[item.get("voice", lang)], item.get("lang", lang)


def made_from(lang: str, text: str, voice_id: str | None = None) -> str:
    """What a slide's audio depends on: the voice, the dictionary rules whose words
    occur in the text, and the text. A new rule re-speaks only the slides it touches.
    `lang` is the spoken language, which picks the dictionary."""
    spec = dictionary(lang)
    rules = [[r["string_to_replace"], r["alias"]] for r in (spec or {}).get("rules", [])
             if r["string_to_replace"].lower() in text.lower()]
    seed = (voice_id or VOICES[lang]) + f"\n{MODEL['model']} {MODEL['quality']}" + (f"\n{json.dumps(rules, ensure_ascii=False)}" if rules else "")
    return hashlib.sha256(f"{seed}\n{text}".encode()).hexdigest()


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--lang", choices=["en", "de"], action="append")
    ap.add_argument("--video", action="store_true", help="the two-minute video's lines")
    ap.add_argument("--site", action="store_true", help="the website's narrated tour")
    ap.add_argument("--dry-run", action="store_true")
    args = ap.parse_args()
    source, audio = ((DECK / "video-narration.json", VIDEO_AUDIO) if args.video else
                     (SITE / "narration.json", SITE / "narration") if args.site else (DECK / "narration.json", DECK / "audio"))
    texts = json.loads(source.read_text(encoding="utf-8"))
    cache = ROOT / ".cache" / "deck-narration"
    cache.mkdir(parents=True, exist_ok=True)
    for lang in args.lang or ["en", "de"]:
        out = audio / lang
        out.mkdir(parents=True, exist_ok=True)
        made_path = out / "texts.json"
        made = json.loads(made_path.read_text()) if made_path.exists() else {}
        todo = []
        for i, item in enumerate(texts[lang], 1):
            name = f"{i:02}.mp3"
            text, voice_id, spoken = line(lang, item)
            digest = made_from(spoken, text, voice_id)
            if made.get(name) != digest or not (out / name).exists():
                todo.append((name, text, digest, voice_id, spoken))
        chars = sum(len(t[1]) for t in todo)
        print(f"{lang}: {len(todo)} of {len(texts[lang])} slides to speak, {chars} characters")
        if args.dry_run:
            continue
        for name, text, digest, voice_id, spoken in todo:
            mp3 = narrate(text, cache, voice=True, voice_id=voice_id, settings=SETTINGS,
                          dictionaries=locators(spoken) or None, language=spoken, **MODEL)
            shutil.copyfile(mp3, out / name)
            made[name] = digest
            made_path.write_text(json.dumps(made, indent=2, sort_keys=True) + "\n")
            print(f"  {name}")
        if args.site:
            site_manifest(lang, texts[lang], out)


if __name__ == "__main__":
    main()
