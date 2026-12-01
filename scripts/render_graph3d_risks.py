"""Renders the 3D health graph, one risk at a time, as a short MP4 for the video and the deck.

The page is the website's live 3D demo (docs/3d/, the synthetic sample graph: no real
person). Each risk gets a simple view: the risk, the scores that estimate it, its marker
codes and the newest value on each, with the side panels hidden and a caption instead.
The camera turns frame by frame, so the motion is the same on any machine.

usage: uv run --python 3.12 --with playwright python scripts/render_graph3d_risks.py \
         OUT.mp4 [--lang de] [--seconds 5] [--risk "Cardiovascular disease" ...]
"""
import argparse
import http.server
import math
import shutil
import subprocess
import tempfile
import threading
from functools import partial
from pathlib import Path

from playwright.sync_api import sync_playwright

ROOT = Path(__file__).resolve().parents[1]
W, H, FPS = 1920, 1080, 30
NAMES_DE = {"Cardiovascular disease": "Herz-Kreislauf-Erkrankung", "Type 2 diabetes": "Typ-2-Diabetes",
            "Chronic kidney disease": "Chronische Nierenerkrankung", "Liver fibrosis": "Leberfibrose",
            "Low cardiorespiratory fitness": "Geringe kardiorespiratorische Fitness", "Osteoporosis": "Osteoporose"}
SAY = {"en": ("Health risk → score → marker → my values", "Synthetic sample graph, no real person"),
       "de": ("Gesundheitsrisiko → Score → Marker → meine Werte", "Synthetischer Beispielgraph, keine reale Person")}

# The simple view: overrides the page's drill-down for a risk, hides its panels, adds a caption.
SIMPLE = """
for (const id of ['side', 'detail', 'history', 'kb-banner', 'caption']) {
  const e = document.getElementById(id); if (e) e.style.setProperty('display', 'none', 'important');
}
const css = document.createElement('style');
css.textContent = '#side,#detail,#history,#kb-banner,#caption{display:none!important}' +
  '#cap3d{position:fixed;left:72px;top:60px;z-index:300;font:-apple-system,BlinkMacSystemFont,sans-serif;color:#f2f4f7}' +
  '#cap3d .k{font:700 26px -apple-system,sans-serif;letter-spacing:.08em;text-transform:uppercase;color:#3d9bff}' +
  '#cap3d .t{font:750 64px -apple-system,sans-serif;margin-top:10px}' +
  '#cap3d .s{font:500 26px -apple-system,sans-serif;color:#9aa4b2;margin-top:12px}' +
  '#foot3d{position:fixed;left:72px;bottom:48px;z-index:300;font:500 22px -apple-system,sans-serif;color:#6b7280}' +
  '#labels div{font-size:24px!important;font-weight:600}#labels div.year,#labels div.depth{display:none!important}' +
  '.scene-nav-info{display:none!important}';
document.head.appendChild(css);
const cap = document.createElement('div'); cap.id = 'cap3d';
cap.innerHTML = '<div class="k"></div><div class="t"></div><div class="s"></div>';
document.body.appendChild(cap);
const foot = document.createElement('div'); foot.id = 'foot3d'; document.body.appendChild(foot);
spinning = false;
window.drillSet = function (n) {
  // The risk, its scores, and only the markers that carry a value of mine, with those values
  // (up to four lab values, the newest Apple Watch week).
  const S = new Set([n]);
  nb(n, ['ESTIMATES']).forEach(s => S.add(s));
  const day = o => (o.d || []).find(x => /^\d{4}-\d{2}-\d{2}/.test(x)) || '';
  markerCodes(n).forEach(c => {
    const vals = nb(c, ['CODED_BY']);
    const lab = vals.filter(o => o.g === 'Lab value').sort((a, b) => day(b).localeCompare(day(a))).slice(0, 4);
    const watch = vals.filter(o => o.g === 'Apple Watch week').sort((a, b) => day(b).localeCompare(day(a))).slice(0, 1);
    if (!lab.length && !watch.length) return;
    S.add(c); lab.forEach(o => S.add(o)); watch.forEach(o => S.add(o));
  });
  return S;
};
window.showRisk = function (name, title, kicker, sub, footText) {
  if (drill.length) goTo(0);
  const r = DATA.nodes.find(n => n.g === 'HealthRisk' && n.n === name);
  cap.querySelector('.k').textContent = kicker;
  cap.querySelector('.t').textContent = title;
  cap.querySelector('.s').textContent = sub;
  foot.textContent = footText;
  // Straight into the drill: the page shows a view this small as a "peek" otherwise.
  setTimeout(() => { drill = [r]; selected = r; showDetail(r); enterDrill(r); }, 400);
};
// Frames the nodes: the camera looks at their centre from a distance that fits them, a little right of
// the middle so the caption on the left stays clear.
window.fit3d = function () {
  const ns = Graph.graphData().nodes.filter(n => n.x !== undefined);
  const c = ns.reduce((a, n) => ({ x: a.x + n.x / ns.length, y: a.y + n.y / ns.length, z: a.z + n.z / ns.length }), { x: 0, y: 0, z: 0 });
  const r = Math.max(...ns.map(n => Math.hypot(n.x - c.x, n.y - c.y, n.z - c.z))) + 20;
  const cam = Graph.camera(), d = r / Math.tan(cam.fov * Math.PI / 360) * 0.78;
  const dir = cam.position.clone().sub(Graph.controls().target).normalize();
  // Look a little above and left of the centre: the nodes sit lower and to the right.
  const right = new cam.up.constructor().crossVectors(cam.up, dir).normalize();
  const t = { x: c.x + cam.up.x * r * 0.16 - right.x * r * 0.22, y: c.y + cam.up.y * r * 0.16 - right.y * r * 0.22,
              z: c.z + cam.up.z * r * 0.16 - right.z * r * 0.22 };
  Graph.controls().target.set(t.x, t.y, t.z);
  cam.position.set(t.x + dir.x * d, t.y + dir.y * d, t.z + dir.z * d);
  cam.lookAt(t.x, t.y, t.z);
  window._orbit = null;
};
window.orbit = function (deg) {
  const c = Graph.controls().target, cam = Graph.camera();
  if (!window._orbit) {
    const p = cam.position;
    window._orbit = { r: Math.hypot(p.x - c.x, p.z - c.z), y: p.y - c.y, a0: Math.atan2(p.z - c.z, p.x - c.x) };
  }
  const o = window._orbit, a = o.a0 + deg * Math.PI / 180;
  cam.position.set(c.x + o.r * Math.cos(a), c.y + o.y, c.z + o.r * Math.sin(a));
  cam.lookAt(c);
};
"""


def serve(directory: Path) -> tuple[http.server.ThreadingHTTPServer, int]:
    handler = partial(http.server.SimpleHTTPRequestHandler, directory=str(directory))
    handler.log_message = lambda *a: None
    httpd = http.server.ThreadingHTTPServer(("127.0.0.1", 0), handler)
    threading.Thread(target=httpd.serve_forever, daemon=True).start()
    return httpd, httpd.server_address[1]


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("out")
    ap.add_argument("--lang", choices=["en", "de"], default="en")
    ap.add_argument("--seconds", type=float, default=5.0, help="per risk")
    ap.add_argument("--turn", type=float, default=50.0, help="degrees the camera turns per risk")
    ap.add_argument("--risk", action="append")
    args = ap.parse_args()
    risks = args.risk or ["Cardiovascular disease", "Type 2 diabetes", "Chronic kidney disease"]
    kicker, foot = SAY[args.lang]
    out = Path(args.out).resolve()
    httpd, port = serve(ROOT / "docs")
    frames = Path(tempfile.mkdtemp(prefix="g3d-"))
    n = 0
    try:
        with sync_playwright() as p:
            browser = p.chromium.launch(channel="chrome", args=["--use-angle=metal", "--enable-gpu"])
            page = browser.new_page(viewport={"width": W, "height": H})
            lang = "?lang=de" if args.lang == "de" else ""
            page.goto(f"http://127.0.0.1:{port}/3d/{lang}", wait_until="load")
            page.wait_for_timeout(4000)
            page.evaluate(SIMPLE)
            for risk in risks:
                title = NAMES_DE.get(risk, risk) if args.lang == "de" else risk
                page.evaluate("([a,b,c,d,e]) => showRisk(a,b,c,d,e)", [risk, title, kicker, "", foot])
                page.wait_for_timeout(6500)                      # the drill grows and settles
                page.evaluate("Graph._fitted = true; Graph.cooldownTicks(0); fit3d()")
                page.wait_for_timeout(500)
                k = round(args.seconds * FPS)
                for f in range(k):
                    page.evaluate(f"orbit({args.turn * f / k:.3f})")
                    page.wait_for_timeout(16)
                    page.screenshot(path=str(frames / f"{n:05d}.jpg"), type="jpeg", quality=92)
                    n += 1
            browser.close()
    finally:
        httpd.shutdown()
    subprocess.run(["ffmpeg", "-v", "error", "-y", "-framerate", str(FPS), "-i", str(frames / "%05d.jpg"),
                    "-c:v", "libx264", "-crf", "18", "-pix_fmt", "yuv420p", str(out)], check=True)
    shutil.rmtree(frames)
    print(f"wrote {out} ({n} frames, {n / FPS:.1f} s)")


if __name__ == "__main__":
    main()
