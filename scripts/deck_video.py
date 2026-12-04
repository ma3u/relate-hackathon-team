"""Records the deck (docs/slides.html) as the two-minute demo video, one per language.

    .venv/bin/python scripts/deck_narration.py --video      # the video's narration, once
    .venv/bin/python scripts/deck_video.py [--lang en|de] [--out DIR]

Headless Chrome plays the deck exactly as a visitor sees it with narration on, but
with the video's shorter lines (docs/presentation/video-narration.json, spoken into
.cache/deck-video/audio/<lang>/): each slide's steps follow its narration, and the
deck turns the page when a line ends. The screen comes from the DevTools screencast,
with each frame's time; each line's audio is laid back at the moment it started
playing in the page, so picture and voice stay in sync. Everything on the slides is
synthetic sample data, so the result needs no vault.

Writes <out>/klarbefund-<lang>.mp4 (1920×1080, H.264, AAC), klarbefund-<lang>-upload.mp4
(the same in two passes under UPLOAD_MB, small enough for a browser upload), <lang>.srt
(captions, one cue per sentence), <lang>-timing.json (when each line starts) and
thumbnail-<lang>.jpg (the title slide). Default out: .cache/deck-video.
"""
from __future__ import annotations

import argparse
import asyncio
import base64
import functools
import http.server
import json
import mimetypes
import re
import shutil
import socket
import subprocess
import tempfile
import threading
import time
import urllib.parse
from pathlib import Path

import websockets

ROOT = Path(__file__).resolve().parents[1]
DOCS = ROOT / "docs"
AUDIO = ROOT / ".cache" / "deck-video" / "audio"
CHROME = "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome"
W, H, FPS = 1920, 1080, 30
GAP = 600       # ms between one line's end and the next slide (the deck's own pause is 1200)
HOLD = 3.0      # seconds on the last slide after the last line
UPLOAD_MB = 9.5  # the upload copy's size limit
# For the recording only: no navigation bar, no hints to click or tap, the stage filling the
# frame, and the phones a little smaller so their full height fits it.
VIDEO_CSS = (".nav,.hint,#stage .slide:first-child p:last-of-type{display:none!important}"
             f"#stage{{transform:translate(-50%,-50%) scale({W / 1600})!important}}"
             ".phone{transform:scale(.92);transform-origin:50% 0}")
# The 3D page keeps drawing once loaded, which starves the screencast on the slides after it:
# blank it when its slide closes (the deck loads it again when the slide opens).
VIDEO_JS = """<script>{ const go0 = go; go = i => { go0(i);
  if (!slides[cur].contains(k3d) && k3d.getAttribute("src") && k3d.getAttribute("src") !== "about:blank") k3d.setAttribute("src", "about:blank"); }; }</script>"""


class Handler(http.server.SimpleHTTPRequestHandler):
    """Serves docs/ as GitHub Pages does (with byte ranges, so a clip can start mid-way),
    with the video's narration in place of the deck's."""

    def log_message(self, *a):
        pass

    def send_file(self, path: Path, kind: str, body: bytes | None = None):
        data = body if body is not None else path.read_bytes()
        m = re.fullmatch(r"bytes=(\d*)-(\d*)", self.headers.get("Range", ""))
        if m and data:
            a = int(m[1]) if m[1] else max(0, len(data) - int(m[2] or 0))
            b = min(int(m[2]), len(data) - 1) if m[1] and m[2] else len(data) - 1
            self.send_response(206)
            self.send_header("Content-Range", f"bytes {a}-{b}/{len(data)}")
            data = data[a:b + 1]
        else:
            self.send_response(200)
        self.send_header("Content-Type", kind)
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Accept-Ranges", "bytes")
        self.end_headers()
        if self.command != "HEAD":
            self.wfile.write(data)

    def do_HEAD(self):
        self.do_GET()

    def do_GET(self):
        p = urllib.parse.unquote(self.path.split("?")[0].split("#")[0])
        if p == "/slides.html":
            s = (DOCS / "slides.html").read_text(encoding="utf-8")
            pause = "setTimeout(() => { if (narrating) go(cur + 1); }, 1200)"
            assert pause in s, "the deck's page turn changed; update deck_video.py"
            s = s.replace(pause, pause.replace("1200", str(GAP)))
            s = s.replace("</style>", VIDEO_CSS + "</style>", 1).replace("</body>", VIDEO_JS + "</body>", 1)
            return self.send_file(Path(), "text/html; charset=utf-8", s.encode())
        if p == "/presentation/narration.json":
            return self.send_file(DOCS / "presentation" / "video-narration.json", "application/json")
        m = re.fullmatch(r"/presentation/audio/(en|de)/(\d\d)\.mp3", p)
        if m:
            return self.send_file(AUDIO / m[1] / f"{m[2]}.mp3", "audio/mpeg")
        f = (DOCS / p.lstrip("/")).resolve()
        if f.is_dir():
            f = f / "index.html"
        if not f.is_relative_to(DOCS) or not f.is_file():
            return self.send_error(404)
        return self.send_file(f, mimetypes.guess_type(f.name)[0] or "application/octet-stream")


class Server(http.server.ThreadingHTTPServer):
    def handle_error(self, request, client_address):
        pass   # the browser drops a media request it no longer needs; nothing to report


def serve() -> tuple[http.server.ThreadingHTTPServer, int]:
    srv = Server(("127.0.0.1", 0), functools.partial(Handler, directory=str(DOCS)))
    threading.Thread(target=srv.serve_forever, daemon=True).start()
    return srv, srv.server_address[1]


def free_port() -> int:
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


class CDP:
    def __init__(self, ws):
        self.ws, self.n, self.waiting, self.handlers = ws, 0, {}, {}

    async def pump(self):
        async for raw in self.ws:
            msg = json.loads(raw)
            if "id" in msg and msg["id"] in self.waiting:
                self.waiting.pop(msg["id"]).set_result(msg)
            elif msg.get("method") in self.handlers:
                # A handler may send (the screencast's ack): run it beside the reader, not inside it.
                asyncio.create_task(self.handlers[msg["method"]](msg["params"]))

    async def send(self, method: str, **params):
        self.n += 1
        fut = asyncio.get_running_loop().create_future()
        self.waiting[self.n] = fut
        await self.ws.send(json.dumps({"id": self.n, "method": method, "params": params}))
        msg = await fut
        if "error" in msg:
            raise RuntimeError(f"{method}: {msg['error']}")
        return msg.get("result", {})

    async def js(self, expr: str):
        r = await self.send("Runtime.evaluate", expression=expr, awaitPromise=True, returnByValue=True)
        if "exceptionDetails" in r:
            raise RuntimeError(f"{expr[:60]}: {r['exceptionDetails']}")
        return r["result"].get("value")


async def record(lang: str, port: int, frames: Path) -> tuple[list[tuple[float, str]], list[dict], float]:
    dbg = free_port()
    profile = tempfile.mkdtemp(prefix="deck-video-")
    chrome = subprocess.Popen([CHROME, "--headless=new", f"--remote-debugging-port={dbg}", f"--user-data-dir={profile}",
                               f"--window-size={W},{H}", "--hide-scrollbars", "--mute-audio", "--force-device-scale-factor=1",
                               "--autoplay-policy=no-user-gesture-required",
                               "--no-first-run", "--no-default-browser-check", "about:blank"],
                              stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        for _ in range(100):
            try:
                with socket.create_connection(("127.0.0.1", dbg), timeout=.2):
                    break
            except OSError:
                time.sleep(.1)
        out = subprocess.run(["curl", "-s", f"http://127.0.0.1:{dbg}/json/list"], capture_output=True, text=True).stdout
        page = next(t for t in json.loads(out) if t["type"] == "page")
        async with websockets.connect(page["webSocketDebuggerUrl"], max_size=None) as ws:
            cdp = CDP(ws)
            pump = asyncio.create_task(cdp.pump())
            shots: list[tuple[float, str]] = []

            async def frame(p):
                name = f"{len(shots):05}.jpg"
                (frames / name).write_bytes(base64.b64decode(p["data"]))
                shots.append((p["metadata"]["timestamp"], name))
                await cdp.send("Page.screencastFrameAck", sessionId=p["sessionId"])

            cdp.handlers["Page.screencastFrame"] = frame
            await cdp.send("Page.enable")
            await cdp.send("Emulation.setDeviceMetricsOverride", width=W, height=H, deviceScaleFactor=1, mobile=False)
            await cdp.send("Page.navigate", url=f"http://127.0.0.1:{port}/slides.html#1")
            await asyncio.sleep(2)
            await cdp.js(f"""(async () => {{
                setLang({json.dumps(lang)});
                window.__log = [];
                const v = document.getElementById("voice");
                v.addEventListener("playing", () => __log.push({{e: "play", src: v.currentSrc, t: Date.now() / 1000 - v.currentTime}}));
                v.addEventListener("ended", () => __log.push({{e: "end", src: v.currentSrc, t: Date.now() / 1000}}));
                // A line that stops before its end would put the voice out of step with the picture.
                v.addEventListener("pause", () => {{ if (!v.ended && v.currentTime > 0) __log.push({{e: "stop", src: v.currentSrc, at: v.currentTime}}); }});
                // Every picture and video the slides show, loaded before the recording starts.
                await Promise.all([...document.images].map(i => i.decode().catch(() => {{}})));
                await document.fonts.ready;
            }})()""")
            # Load the 3D page once (it takes the longest), then go back to the title slide.
            await cdp.js("go(7)")
            await asyncio.sleep(8)
            await cdp.js("go(0)")
            await asyncio.sleep(2)
            await cdp.send("Page.startScreencast", format="jpeg", quality=92, maxWidth=W, maxHeight=H, everyNthFrame=1)
            await asyncio.sleep(1.5)
            await cdp.js("document.getElementById('narr').click()")
            last = len(json.loads((DOCS / "presentation" / "video-narration.json").read_text())[lang])
            while True:
                await asyncio.sleep(.5)
                log = await cdp.js("__log")
                if any(x["e"] == "stop" for x in log):
                    raise RuntimeError(f"a line stopped before its end: {log}")
                if any(x["e"] == "end" and x["src"].endswith(f"/{last:02}.mp3") for x in log):
                    break
            await asyncio.sleep(HOLD)
            end = time.time()
            await cdp.send("Page.stopScreencast")
            await asyncio.sleep(.3)
            pump.cancel()
            return shots, log, end
    finally:
        chrome.terminate()
        chrome.wait()
        shutil.rmtree(profile, ignore_errors=True)


def srt_time(s: float) -> str:
    ms = round(s * 1000)
    return f"{ms // 3600000:02}:{ms // 60000 % 60:02}:{ms // 1000 % 60:02},{ms % 1000:03}"


def captions(lang: str, plays: list[tuple[float, int, float]]) -> str:
    """One cue per sentence, each line's time shared out by the sentences' lengths."""
    texts = json.loads((DOCS / "presentation" / "video-narration.json").read_text(encoding="utf-8"))[lang]
    cues = []
    for start, i, dur in plays:
        item = texts[i - 1]
        text = item if isinstance(item, str) else item["text"]
        parts = [p for p in re.split(r"(?<=[.!?])\s+", text) if p]
        total, t = sum(len(p) for p in parts), start
        for p in parts:
            d = dur * len(p) / total
            cues.append((t, t + d, p))
            t += d
    return "".join(f"{n}\n{srt_time(a)} --> {srt_time(b)}\n{t}\n\n" for n, (a, b, t) in enumerate(cues, 1))


def build(lang: str, out: Path) -> None:
    srv, port = serve()
    work = Path(tempfile.mkdtemp(prefix=f"deck-video-{lang}-"))
    frames = work / "frames"
    frames.mkdir()
    try:
        shots, log, end = asyncio.run(record(lang, port, frames))
    finally:
        srv.shutdown()
    t0 = shots[0][0]
    # Exactly 30 frames a second: each one is the newest screencast frame at its moment.
    # (ffmpeg's concat list would hold every image for at least 1/25 s and stretch the picture.)
    seq = work / "seq"
    seq.mkdir()
    k, j = 0, 0
    while k / FPS <= end - t0:
        while j + 1 < len(shots) and shots[j + 1][0] - t0 <= k / FPS:
            j += 1
        (seq / f"{k:06}.jpg").hardlink_to(frames / shots[j][1])
        k += 1
    plays = []
    for x in log:
        if x["e"] == "play":
            i = int(x["src"][-6:-4])
            mp3 = AUDIO / lang / f"{i:02}.mp3"
            dur = float(subprocess.run(["ffprobe", "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", str(mp3)],
                                       capture_output=True, text=True).stdout)
            plays.append((x["t"] - t0, i, dur))
    assert [i for _, i, _ in plays] == list(range(1, len(plays) + 1)), f"lines out of order: {plays}"
    inputs, chains = [], []
    for k, (at, i, _) in enumerate(plays):
        inputs += ["-i", str(AUDIO / lang / f"{i:02}.mp3")]
        chains.append(f"[{k + 1}:a]aresample=48000,aformat=channel_layouts=stereo,adelay={round(at * 1000)}:all=1[a{k}]")
    mix = ";".join(chains) + ";" + "".join(f"[a{k}]" for k in range(len(plays))) + \
        f"amix=inputs={len(plays)}:normalize=0,loudnorm=I=-16:TP=-1.5:LRA=11,aresample=48000[a]"
    out.mkdir(parents=True, exist_ok=True)
    mp4 = out / f"klarbefund-{lang}.mp4"
    subprocess.run(["ffmpeg", "-y", "-v", "error", "-framerate", str(FPS), "-i", str(seq / "%06d.jpg"), *inputs,
                    "-filter_complex", mix + ";[0:v]format=yuv420p[v]", "-map", "[v]", "-map", "[a]",
                    "-c:v", "libx264", "-preset", "slow", "-crf", "18", "-c:a", "aac", "-b:a", "192k",
                    "-t", f"{end - t0:.3f}", "-movflags", "+faststart", str(mp4)], check=True)
    (out / f"{lang}.srt").write_text(captions(lang, plays), encoding="utf-8")
    (out / f"{lang}-timing.json").write_text(json.dumps({"lines": [{"slide": i, "at": round(at, 2), "seconds": round(d, 2)} for at, i, d in plays],
                                                         "frames": len(shots), "length": round(end - t0, 2)}, indent=1) + "\n")
    # The thumbnail: the title slide, once the graph has drawn.
    subprocess.run(["ffmpeg", "-y", "-v", "error", "-ss", "1.2", "-i", str(mp4), "-frames:v", "1", "-q:v", "2",
                    str(out / f"thumbnail-{lang}.jpg")], check=True)
    # The upload copy: two passes at the bitrate that fills UPLOAD_MB (2 % for the container).
    audio_k = 96
    video_k = int(UPLOAD_MB * 8e3 * .98 / (end - t0) - audio_k)
    up = out / f"klarbefund-{lang}-upload.mp4"
    for n in (1, 2):
        subprocess.run(["ffmpeg", "-y", "-v", "error", "-i", str(mp4), "-c:v", "libx264", "-preset", "slow", "-b:v", f"{video_k}k",
                        "-pass", str(n), "-passlogfile", str(work / "pass"),
                        *(["-an", "-f", "null", "/dev/null"] if n == 1 else
                          ["-c:a", "aac", "-b:a", f"{audio_k}k", "-movflags", "+faststart", str(up)])], check=True, cwd=work)
    span = end - t0
    print(f"{lang}: {mp4} {int(span // 60)}:{span % 60:04.1f}, {len(shots)} frames ({len(shots) / span:.0f} per second); "
          f"upload copy {up.stat().st_size / 1e6:.1f} MB at {video_k} kbit/s")
    shutil.rmtree(work, ignore_errors=True)


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--lang", choices=["en", "de"], action="append")
    ap.add_argument("--out", type=Path, default=ROOT / ".cache" / "deck-video")
    args = ap.parse_args()
    for lang in args.lang or ["en", "de"]:
        lines = len(json.loads((DOCS / "presentation" / "video-narration.json").read_text())[lang])
        missing = [n for n in range(1, lines + 1) if not (AUDIO / lang / f"{n:02}.mp3").exists()]
        if missing:
            raise SystemExit(f"{lang}: no video narration yet; run scripts/deck_narration.py --video")
        build(lang, args.out)


if __name__ == "__main__":
    main()
