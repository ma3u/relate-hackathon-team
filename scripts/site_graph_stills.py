#!/usr/bin/env python3
"""Renders the website's seven stills of the 3D view (docs/site/graph/0N-*.jpg).

The same page Klarbefund for Mac opens, built by scripts/graph3d.py from the
synthetic sample graph (examples/health-graph/health.rl) with this checkout's
knowledge layer seeded on a copy, so no real person's data. Shown in headless
Chrome at 1600 × 1000 (the size site.js scales the live demo from): health
risks, evidence, a study opened with its quality gate (searched as "CLEAR"),
anamnesis, measures, documents and everything.

    uv run --python 3.12 --with playwright python scripts/site_graph_stills.py --lang de   # 0N-*-de.jpg
    uv run --python 3.12 --with playwright python scripts/site_graph_stills.py             # 0N-*.jpg

Needs the repo's .venv (relate-db) for the seeding and the relate CLI (or RELATE_BIN).
"""
import argparse
import functools
import http.server
import shutil
import subprocess
import sys
import tempfile
import threading
import time
from pathlib import Path

from playwright.sync_api import sync_playwright

ROOT = Path(__file__).resolve().parent.parent
SAMPLE = ROOT / "examples" / "health-graph" / "health.rl"
OUT = ROOT / "docs" / "site" / "graph"
VENV_PY = ROOT / ".venv" / "bin" / "python"
CDN = '<script src="https://cdn.jsdelivr.net/npm/3d-force-graph@1.80.1/dist/3d-force-graph.min.js"></script>'
LIB = ROOT / "docs" / "3d" / "3d-force-graph.min.js"
# file name, the page's step (0..5), and whether a study is opened in it
VIEWS = [("01-risks", 0, False), ("02-evidence", 1, False), ("03-study", 1, True), ("04-anamnesis", 2, False),
         ("05-measures", 3, False), ("06-documents", 4, False), ("07-everything", 5, False)]


def build(tmp: Path, lang: str) -> Path:
    db = tmp / "sample.rl"
    shutil.copy(SAMPLE, db)
    py = str(VENV_PY if VENV_PY.exists() else sys.executable)
    subprocess.run([py, "-m", "health_graph", "knowledge", "--db", str(db)], cwd=ROOT, check=True, stdout=subprocess.DEVNULL)
    site = tmp / "site"
    site.mkdir()
    page = site / "index.html"
    subprocess.run([py, str(ROOT / "scripts" / "graph3d.py"), "--db", str(db), "--out", str(page), "--lang", lang],
                   cwd=ROOT, check=True)
    html = page.read_text(encoding="utf-8")
    if html.count(CDN) != 1:
        sys.exit("graph3d page does not load the expected 3d-force-graph 1.80.1 from jsDelivr")
    page.write_text(html.replace(CDN, '<script src="3d-force-graph.min.js"></script>'), encoding="utf-8")
    shutil.copy(LIB, site / LIB.name)
    return site


class Quiet(http.server.SimpleHTTPRequestHandler):
    def log_message(self, *args) -> None:
        pass


def settle(page) -> None:
    """The page frames the layout once it stands (onEngineStop → fitView, 900 ms)."""
    page.wait_for_function("typeof Graph !== 'undefined' && Graph._fitted", timeout=30000)
    time.sleep(1.8)


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--lang", choices=["en", "de"], default="en")
    a = ap.parse_args()
    suffix = "-de" if a.lang == "de" else ""
    with tempfile.TemporaryDirectory() as tmp:
        site = build(Path(tmp), a.lang)
        handler = functools.partial(Quiet, directory=str(site))
        server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), handler)
        threading.Thread(target=server.serve_forever, daemon=True).start()
        url = f"http://127.0.0.1:{server.server_address[1]}/"
        try:
            with sync_playwright() as p:
                browser = p.chromium.launch(channel="chrome", args=["--use-angle=swiftshader", "--enable-unsafe-swiftshader"])
                page = browser.new_page(viewport={"width": 1600, "height": 1000})
                page.goto(url, wait_until="load")
                page.evaluate("spinning = false")  # the opening turn: the stills stand still
                settle(page)
                for name, step, study in VIEWS:
                    if page.evaluate("stage") != step or page.evaluate("drill.length"):
                        page.evaluate("Graph._fitted = false")
                        page.click(f"#steps button >> nth={step}")
                        settle(page)
                    if study:
                        page.fill("#q", "CLEAR")
                        page.click("#hits button:has-text('CLEAR Outcomes')")
                        time.sleep(1.2)  # it flies to the study, then opens its chain (and frames it once it stands)
                        settle(page)
                    out = OUT / f"{name}{suffix}.jpg"
                    page.screenshot(path=str(out), type="jpeg", quality=86, timeout=120000)
                    print(f"wrote {out.relative_to(ROOT)}")
                    if study:
                        page.fill("#q", "")  # the next views without the search hits
                browser.close()
        finally:
            server.shutdown()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
