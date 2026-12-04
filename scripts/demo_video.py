"""Builds the demo video (max 3 minutes) from a storyboard: narrated segments,
each with one visual: a card, a phone screenshot, a GIF, a scroll through the
dashboard, or a screen recording.

    .venv/bin/python scripts/demo_video.py ~/RelateHealth/demo/video.json [--voice] [--only ID]

The storyboard and everything it produces live in the encrypted vault: the
dashboard and the Claude Desktop recording show real health data. Narration
comes from ElevenLabs (ELEVENLABS_API_KEY and ELEVENLABS_VOICE_ID in .env), one
file per segment, cached by its text, so a changed line costs only that line.
Without --voice, silent placeholders as long as the text would take are used.

Storyboard (JSON): {"title": ..., "voice_id", "voice_settings", "voice_fx", "pronunciation",
"segments": [{"id", "text", "visual": {...}, "min": seconds}]}. "pronunciation" names a
dictionary file in the repository (docs/presentation/pronunciation-de.json, uploaded with
scripts/pronunciation_dictionary.py) whose rules ElevenLabs applies. Visual types:
  card   {"type": "card", "kicker", "title", "body"}           rendered HTML
  slide  {"type": "slide", "kicker", "title", "bullets", "images" | "stats" | "video", "phones"}
                                                               a presentation slide: text left, visual right
  phone  {"type": "phone", "images": [...], "caption"}         screenshots side by side
  gif    {"type": "gif", "src", "caption"}                     an animation, looped to fit
  image  {"type": "image", "src", "still"}                     a still, slowly pushed in (still: true holds it)
  scroll {"type": "scroll", "src", "caption"}                  a tall PNG, panned top to bottom
  video  {"type": "video", "src", "start", "end", "fit"}       a recording; fit: true speeds it to the segment
"""
from __future__ import annotations

import argparse
import hashlib
import html
import json
import os
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
CHROME = "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome"
W, H, FPS = 1920, 1080, 30
WPM = 150  # placeholder pace without a voice

CSS = """
*{box-sizing:border-box}html,body{margin:0;width:1920px;height:1080px;overflow:hidden}
body{background:#0e1116;color:#f2f3f5;font-family:-apple-system,"SF Pro Display","Helvetica Neue",Arial,sans-serif;
display:flex;flex-direction:column;justify-content:center;padding:0 140px}
.kicker{color:#5aa2ff;font-size:30px;font-weight:600;letter-spacing:.04em;text-transform:uppercase;margin:0 0 18px}
h1{font-size:92px;line-height:1.05;margin:0 0 30px;font-weight:750;max-width:1500px}
.body{font-size:38px;line-height:1.4;color:#c7cbd3;max-width:1450px;white-space:pre-line}
.stage{align-items:center;padding:60px 80px 120px}
.row{display:flex;gap:56px;align-items:center;justify-content:center;height:820px}
.row img{height:820px;border-radius:44px;box-shadow:0 30px 80px rgba(0,0,0,.55);border:8px solid #1d2128}
.cap{position:absolute;left:0;right:0;bottom:46px;text-align:center;font-size:36px;color:#dfe3ea;font-weight:500}
.brand{position:absolute;right:56px;top:40px;font-size:24px;color:#7d8590}
.slide{display:block;padding:0}.slide .left{position:absolute;left:110px;top:150px;width:700px;bottom:150px;
display:flex;flex-direction:column;justify-content:center}
.slide h1{font-size:64px;line-height:1.08;margin:0 0 34px;max-width:700px;text-wrap:balance}
.slide ul{margin:0;padding:0;list-style:none;display:flex;flex-direction:column;gap:22px}
.slide li{font-size:31px;line-height:1.35;color:#c7cbd3;padding-left:34px;position:relative}
.slide li::before{content:"";position:absolute;left:0;top:15px;width:14px;height:14px;border-radius:50%;background:#5aa2ff}
.slide .right{position:absolute;left:880px;right:90px;top:110px;bottom:130px;display:flex;gap:28px;
align-items:center;justify-content:center}
.slide .right img{max-width:100%;max-height:100%;object-fit:contain;border-radius:18px;box-shadow:0 30px 80px rgba(0,0,0,.5)}
.slide .right.phones img{border-radius:34px;border:6px solid #1d2128;max-width:calc((100% - 28px * 3) / 4)}
.slide .right.two img{max-width:calc((100% - 28px) / 2)}
.stats{display:grid;grid-template-columns:1fr 1fr;gap:26px;width:100%}
.stat{background:#151a21;border:1px solid #232a33;border-radius:20px;padding:30px 34px}
.stat b{display:block;font-size:78px;line-height:1;font-weight:800;color:#fff}.stat span{font-size:26px;color:#aab1bc}
.foot{position:absolute;left:110px;right:90px;bottom:48px;display:flex;justify-content:space-between;font-size:22px;color:#6b7280}
.bar{position:absolute;left:0;bottom:0;height:6px;background:#5aa2ff}
"""


def esc(s) -> str:
    return html.escape(str(s or ""))


def run(cmd: list[str]) -> None:
    subprocess.run(cmd, check=True, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)


def render_html(page: str, png: Path, work: Path) -> None:
    src = work / (png.stem + ".html")
    src.write_text(f"<!doctype html><meta charset=utf-8><style>{CSS}</style>{page}", encoding="utf-8")
    run([CHROME, "--headless=new", "--disable-gpu", "--hide-scrollbars", f"--window-size={W},{H}",
         "--force-device-scale-factor=1", f"--screenshot={png}", f"file://{src}"])


def caption(text: str) -> str:
    return f'<div class="cap">{esc(text)}</div>' if text else ""


def brand(title: str) -> str:
    return f'<div class="brand">{esc(title)}</div>'


def duration(path: Path) -> float:
    out = subprocess.run(["ffprobe", "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", str(path)],
                         capture_output=True, text=True, check=True).stdout
    return float(out.strip())


# ── narration ────────────────────────────────────────────────────────────────
def env() -> dict[str, str]:
    values = {}
    for line in (ROOT / ".env").read_text().splitlines():
        if "=" in line and not line.lstrip().startswith("#"):
            k, v = line.split("=", 1)
            values[k.strip()] = v.strip().strip('"')
    return values


def narrate(text: str, out_dir: Path, voice: bool, voice_id: str | None = None, settings: dict | None = None,
            dictionaries: list[dict] | None = None, model: str = "eleven_multilingual_v2",
            language: str | None = None, quality: str = "mp3_44100_128") -> Path:
    # The cache key covers the voice too, so switching voices never reuses old audio.
    key = hashlib.sha256(text.encode()).hexdigest()[:16]
    if voice_id:
        key += "-" + hashlib.sha256((voice_id + json.dumps(settings or {}, sort_keys=True)).encode()).hexdigest()[:8]
    if dictionaries:  # pronunciation dictionaries (id + version): new rules, new audio
        key += "-" + hashlib.sha256(json.dumps(dictionaries, sort_keys=True).encode()).hexdigest()[:8]
    if (model, language, quality) != ("eleven_multilingual_v2", None, "mp3_44100_128"):  # another model, another file
        key += "-" + hashlib.sha256(f"{model}|{language}|{quality}".encode()).hexdigest()[:8]
    mp3 = out_dir / f"{key}.mp3"
    if mp3.exists():
        return mp3
    if not voice:
        silent = out_dir / f"{key}-silent.m4a"
        if not silent.exists():
            seconds = max(2.0, len(text.split()) / WPM * 60)
            run(["ffmpeg", "-y", "-f", "lavfi", "-i", "anullsrc=r=44100:cl=stereo", "-t", f"{seconds:.2f}", str(silent)])
        return silent
    e = env()
    request = {"text": text, "model_id": model,
               "voice_settings": settings or {"stability": 0.5, "similarity_boost": 0.8, "style": 0.2}}
    if dictionaries:
        request["pronunciation_dictionary_locators"] = dictionaries
    if language:
        request["language_code"] = language
    body = json.dumps(request)
    url = f"https://api.elevenlabs.io/v1/text-to-speech/{voice_id or e['ELEVENLABS_VOICE_ID']}?output_format={quality}"
    # The key goes to curl on stdin (a config file), never on the command line.
    cfg = f'header = "xi-api-key: {e["ELEVENLABS_API_KEY"]}"\nheader = "Content-Type: application/json"\n'
    res = subprocess.run(["curl", "-s", "-f", "-o", str(mp3), "-X", "POST", url, "-K", "-", "--data-binary", body],
                         input=cfg, text=True, capture_output=True)
    if res.returncode != 0:
        mp3.unlink(missing_ok=True)
        sys.exit(f"ElevenLabs refused the segment (curl {res.returncode}); nothing else was sent")
    return mp3


# ── visuals ──────────────────────────────────────────────────────────────────
def clip(seg: dict, seconds: float, work: Path, title: str, base: Path) -> Path:
    v = seg["visual"]
    out = work / f"{seg['id']}.mp4"
    enc = ["-c:v", "libx264", "-pix_fmt", "yuv420p", "-r", str(FPS), "-t", f"{seconds:.3f}", "-an"]
    fit = (f"scale={W}:{H}:force_original_aspect_ratio=decrease,"
           f"pad={W}:{H}:(ow-iw)/2:(oh-ih)/2:color=0x0e1116,setsar=1")
    if v["type"] == "slide":
        png = work / f"{seg['id']}.png"
        right = ""
        imgs = v.get("images", [])
        if v.get("stats"):
            right = '<div class="right"><div class="stats">' + "".join(
                f'<div class="stat"><b>{esc(n)}</b><span>{esc(l)}</span></div>' for n, l in v["stats"]) + "</div></div>"
        elif imgs:
            cls = "phones" if v.get("phones") else ("two" if len(imgs) == 2 else "")
            right = f'<div class="right {cls}">' + "".join(
                f'<img src="file://{(base / i).resolve()}">' for i in imgs) + "</div>"
        bullets = "".join(f"<li>{esc(x)}</li>" for x in v.get("bullets", []))
        n, total = seg.get("_n", 1), seg.get("_total", 1)
        render_html(f'<body class="slide"><div class="left"><p class="kicker">{esc(v.get("kicker"))}</p>'
                    f'<h1>{esc(v["title"])}</h1><ul>{bullets}</ul></div>{right}'
                    f'<div class="foot"><span>{esc(title)}</span><span>{n} / {total}</span></div>'
                    f'<div class="bar" style="width:{100 * n / total:.1f}%"></div>', png, work)
        if v.get("video"):  # a recording inside the slide's right-hand box
            src = (base / v["video"]).resolve()
            speed = duration(src) / seconds
            box_w, box_h, x, y = W - 880 - 90, H - 110 - 130, 880, 110
            run(["ffmpeg", "-y", "-loop", "1", "-i", str(png), "-i", str(src), "-filter_complex",
                 f"[1:v]setpts=PTS/{speed:.4f},scale={box_w}:{box_h}:force_original_aspect_ratio=decrease[r];"
                 f"[0:v][r]overlay=x={x}+({box_w}-overlay_w)/2:y={y}+({box_h}-overlay_h)/2:shortest=0",
                 *enc, str(out)])
        else:
            run(["ffmpeg", "-y", "-loop", "1", "-i", str(png), "-vf", f"{fit},fade=in:0:10", *enc, str(out)])
    elif v["type"] == "card":
        png = work / f"{seg['id']}.png"
        render_html(f'<p class="kicker">{esc(v.get("kicker"))}</p><h1>{esc(v["title"])}</h1>'
                    f'<div class="body">{esc(v.get("body"))}</div>{brand(title)}', png, work)
        run(["ffmpeg", "-y", "-loop", "1", "-i", str(png), "-vf", f"{fit},fade=in:0:12", *enc, str(out)])
    elif v["type"] == "phone":
        png = work / f"{seg['id']}.png"
        imgs = "".join(f'<img src="file://{(base / p).resolve()}">' for p in v["images"])
        render_html(f'<body class="stage"><div class="row">{imgs}</div>{caption(v.get("caption"))}{brand(title)}',
                    png, work)
        run(["ffmpeg", "-y", "-loop", "1", "-i", str(png), "-vf", fit, *enc, str(out)])
    elif v["type"] == "image" and v.get("still"):
        src = (base / v["src"]).resolve()
        run(["ffmpeg", "-y", "-loop", "1", "-i", str(src), "-vf", f"{fit},fade=in:0:10", *enc, str(out)])
    elif v["type"] == "image":
        src = (base / v["src"]).resolve()
        # A still, with a slow push-in so it does not sit dead on screen.
        zoom = (f"{fit},scale=2*{W}:2*{H},zoompan=z='min(1+0.0006*on,1.06)':d={int(seconds * FPS)}:"
                f"x='iw/2-(iw/zoom/2)':y='ih/2-(ih/zoom/2)':s={W}x{H}:fps={FPS}")
        run(["ffmpeg", "-y", "-loop", "1", "-i", str(src), "-vf", zoom, *enc, str(out)])
    elif v["type"] == "gif":
        src = (base / v["src"]).resolve()
        run(["ffmpeg", "-y", "-stream_loop", "-1", "-i", str(src), "-vf", fit, *enc, str(out)])
    elif v["type"] == "scroll":
        src = (base / v["src"]).resolve()
        # Scale to the frame's width, then pan from the top to the bottom over the segment.
        pan = (f"scale={W}:-2,crop={W}:{H}:0:'min(ih-{H},max(0,(ih-{H})*(t-1)/{max(seconds - 2, 1):.2f}))',"
               f"setsar=1")
        run(["ffmpeg", "-y", "-loop", "1", "-i", str(src), "-vf", pan, *enc, str(out)])
    elif v["type"] == "video":
        src = (base / v["src"]).resolve()
        start = float(v.get("start", 0))
        end = float(v["end"]) if v.get("end") else duration(src)
        # "fit": speed the whole recording up (or down) to the segment's length.
        speed = (end - start) / seconds if v.get("fit") else 1.0
        run(["ffmpeg", "-y", "-ss", f"{start}", "-to", f"{end}", "-i", str(src),
             "-vf", f"setpts=PTS/{speed:.4f},{fit}", *enc, str(out)])
    else:
        sys.exit(f"unknown visual type {v['type']}")
    return out


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("storyboard")
    ap.add_argument("--voice", action="store_true", help="narrate with ElevenLabs (costs characters)")
    ap.add_argument("--only", help="build one segment, for a look")
    args = ap.parse_args()

    board_path = Path(args.storyboard).expanduser()
    if str(ROOT) in str(board_path.resolve()):
        sys.exit("the storyboard and the video belong in the vault, not in the repository")
    board = json.loads(board_path.read_text())
    base = board_path.parent
    work = base / "build"
    audio = base / "audio"
    work.mkdir(exist_ok=True)
    audio.mkdir(exist_ok=True)

    dictionaries = None
    if board.get("pronunciation"):  # English names spoken in English inside German narration
        spec = json.loads((ROOT / board["pronunciation"]).read_text(encoding="utf-8"))
        dictionaries = [{"pronunciation_dictionary_id": spec["dictionary_id"], "version_id": spec["version_id"]}]
    segments = [s for s in board["segments"] if not args.only or s["id"] == args.only]
    for i, s in enumerate(board["segments"], 1):
        s["_n"], s["_total"] = i, len(board["segments"])
    chars = sum(len(s["text"]) for s in segments)
    print(f"{len(segments)} segments, {chars} characters of narration" + (" (ElevenLabs)" if args.voice else " (silent)"))

    clips, voices, srt, t = [], [], [], 0.0
    for i, seg in enumerate(segments, 1):
        mp3 = narrate(seg["text"], audio, args.voice, board.get("voice_id"), board.get("voice_settings"), dictionaries)
        fx = board.get("voice_fx")
        if fx and args.voice:  # deeper and warmer, same timing; cached beside the ElevenLabs file
            deeper = audio / f"{mp3.stem}-fx{fx['semitones']:+g}.wav"
            if not deeper.exists():
                run(["uv", "run", "-q", "--python", "3.12", "--with", "pedalboard", "python",
                     str(ROOT / "scripts" / "voice_fx.py"), str(mp3), str(deeper), str(fx["semitones"])])
            mp3 = deeper
        spoken = duration(mp3)
        seconds = max(spoken + 0.7, seg.get("min", 0))
        clips.append(clip(seg, seconds, work, board.get("title", ""), base))
        padded = work / f"{seg['id']}-voice.m4a"
        run(["ffmpeg", "-y", "-i", str(mp3), "-af", f"apad,atrim=0:{seconds:.3f}", "-ar", "44100", "-ac", "2",
             str(padded)])
        voices.append(padded)
        stamp = lambda x: f"{int(x // 3600):02}:{int(x % 3600 // 60):02}:{int(x % 60):02},{int(x % 1 * 1000):03}"
        srt.append(f"{i}\n{stamp(t)} --> {stamp(t + spoken)}\n{seg['text']}\n")
        t += seconds
        print(f"  {seg['id']:<10} {seconds:5.1f}s  (spoken {spoken:4.1f}s)")

    name = args.only or "demo"
    video_list = work / "clips.txt"
    video_list.write_text("".join(f"file '{c}'\n" for c in clips))
    audio_list = work / "voices.txt"
    audio_list.write_text("".join(f"file '{a}'\n" for a in voices))
    out = base / f"{name}.mp4"
    run(["ffmpeg", "-y", "-f", "concat", "-safe", "0", "-i", str(video_list), "-f", "concat", "-safe", "0",
         "-i", str(audio_list), "-c:v", "copy", "-c:a", "aac", "-b:a", "160k", "-shortest",
         "-movflags", "+faststart", str(out)])
    (base / f"{name}.srt").write_text("\n".join(srt), encoding="utf-8")
    print(f"wrote {out} ({t:.0f} s){'  -- over 3 minutes!' if t > 180 else ''}")


if __name__ == "__main__":
    main()
