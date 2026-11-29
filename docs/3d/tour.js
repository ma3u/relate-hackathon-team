// The guided tour of the live 3D demo, for the "Your graph, in 3D" window on the website
// (docs/index.html shows /3d/?tour in a frame, docs/de/index.html /3d/?tour&lang=de with German
// captions; site.js drives it). It runs only with ?tour, so the
// demo page opened on its own, and the Mac app's page, never load it into play.
//
// A pointer with a label shows each action as a person would do it: it clicks the step, drags to
// rotate, scrolls to zoom, and on "A study, checked" clicks a study and points at its quality gate.
// The camera moves with the pointer; no real mouse events are sent. The parent sends
// {kb: "view", i} (i = the website's view 0..6), {kb: "pause"} and {kb: "play"}; the tour answers
// {kb: "ready"} once the graph stands and {kb: "done", i} after each view. A real click, scroll or key
// in the frame ends the tour and leaves the graph to the visitor ({kb: "user"}).
(function () {
  "use strict";
  if (!/[?&]tour(=|&|$)/.test(location.search) || typeof Graph === "undefined") return;

  // The website's seven views on the page's six steps: the third is a study opened in Evidence.
  var VIEWS = [{ step: 0, tail: "overview" }, { step: 1 }, { step: 1, study: true }, { step: 2 },
    { step: 3 }, { step: 4 }, { step: 5, tail: "fit" }];
  var run = 0, paused = false, stopped = false;
  // The captions in the page's language (the page sets LANG from ?lang=de or its data); step names come from the page.
  var SAY = (typeof LANG !== "undefined" && LANG === "de") ? {
    click: "Klick: ", rotate: "Ziehen zum Drehen", zoomIn: "Scrollen zum Vergrößern", zoomOut: "Scrollen zum Verkleinern",
    study: "Auf eine Studie klicken", gate: "Ihr Qualitätsfilter", ranked: "Ihr Hauptrisiko, eingeordnet", fit: "Klick: Einpassen"
  } : {
    click: "Click: ", rotate: "Drag to rotate", zoomIn: "Scroll to zoom in", zoomOut: "Scroll to zoom out",
    study: "Click a study", gate: "Its quality gate", ranked: "Your main risk, ranked", fit: "Click: Fit view"
  };
  spinning = false;  // the page turns the graph by itself for 30 s; the tour moves it instead

  // ── the pointer ──
  var css = document.createElement("style");
  css.textContent =
    "#tour{position:fixed;left:0;top:0;z-index:200;pointer-events:none;transition:opacity .3s;will-change:transform}" +
    "#tour svg{width:52px;height:52px;filter:drop-shadow(0 2px 4px rgba(0,0,0,.6))}" +
    "#tour .lbl{position:absolute;left:46px;top:40px;white-space:nowrap;background:rgba(13,17,23,.94);color:#e8edf2;" +
    "border:2px solid #19b39a;border-radius:999px;padding:9px 20px;font:600 30px/1.2 -apple-system,BlinkMacSystemFont,sans-serif;" +
    "transition:opacity .25s}" +
    "#tour .lbl:empty{opacity:0}" +
    "#tour .ring{position:absolute;left:-32px;top:-32px;width:64px;height:64px;border-radius:50%;border:4px solid #19b39a;opacity:0}" +
    "#tour .ring.go{animation:tourRing .55s ease-out}" +
    "#tour.down .press{opacity:1}" +
    "#tour .press{position:absolute;left:-19px;top:-19px;width:38px;height:38px;border-radius:50%;background:rgba(25,179,154,.45);opacity:0;transition:opacity .15s}" +
    "@keyframes tourRing{from{transform:scale(.35);opacity:1}to{transform:scale(1.6);opacity:0}}" +
    ".tour-hi{outline:4px solid #19b39a !important;outline-offset:4px;border-radius:8px}";
  document.head.appendChild(css);
  var el = document.createElement("div");
  el.id = "tour";
  el.setAttribute("aria-hidden", "true");
  el.innerHTML = '<div class="press"></div><div class="ring"></div>' +
    '<svg viewBox="0 0 24 24"><path d="M4 2.5v17.2l4.6-4.3 3 6.6 3.1-1.4-3-6.5h6.3z" fill="#fff" stroke="#0e1116" stroke-width="1.4" stroke-linejoin="round"/></svg>' +
    '<div class="lbl"></div>';
  document.body.appendChild(el);
  var lbl = el.querySelector(".lbl"), ring = el.querySelector(".ring");
  var px = innerWidth * 0.55, py = innerHeight * 0.62;
  function place() {
    el.style.transform = "translate(" + px + "px," + py + "px)";
    var left = px > innerWidth * 0.68;  // near the right edge the label goes to the pointer's left
    lbl.style.left = left ? "auto" : "46px";
    lbl.style.right = left ? "8px" : "auto";
  }
  place();
  function say(t) { lbl.textContent = t || ""; }

  // ── time: every wait and tween stops while paused and ends when a newer view starts ──
  function Cancel() {}
  function alive(token) { if (token !== run || stopped) throw new Cancel(); }
  function frame() { return new Promise(function (r) { requestAnimationFrame(r); }); }
  async function sleep(token, ms) {
    var left = ms, last = performance.now();
    while (left > 0) {
      await frame(); alive(token);
      var now = performance.now();
      if (!paused) left -= Math.min(now - last, 100);
      last = now;
    }
  }
  var ease = function (t) { return t < 0.5 ? 4 * t * t * t : 1 - Math.pow(-2 * t + 2, 3) / 2; };
  async function tween(token, ms, fn) {
    var t = 0, last = performance.now();
    while (t < ms) {
      await frame(); alive(token);
      var now = performance.now();
      if (!paused) t = Math.min(ms, t + Math.min(now - last, 100));
      last = now;
      fn(ease(t / ms), t / ms);
    }
  }
  async function moveTo(token, x, y, ms) {
    var x0 = px, y0 = py, d = Math.hypot(x - x0, y - y0);
    await tween(token, ms || Math.min(1100, 380 + d * 0.9), function (k) { px = x0 + (x - x0) * k; py = y0 + (y - y0) * k; place(); });
  }
  async function click(token) {
    el.classList.add("down");
    ring.classList.remove("go"); void ring.offsetWidth; ring.classList.add("go");
    await sleep(token, 160);
    el.classList.remove("down");
  }
  function centre(node) { var r = node.getBoundingClientRect(); return [r.left + Math.min(r.width / 2, 60), r.top + r.height / 2]; }
  function middle() {  // the middle of the graph, between the panels
    var side = document.getElementById("side").getBoundingClientRect();
    var det = document.getElementById("detail"), dr = det.offsetParent ? det.getBoundingClientRect() : null;
    var L = side.right, R = dr && dr.width ? dr.left : innerWidth;
    return [(L + R) / 2, innerHeight * 0.56];
  }
  async function settled(token) {  // the page refits once the layout stands (onEngineStop → fitView 900 ms)
    var t0 = performance.now();
    while (!Graph._fitted && performance.now() - t0 < 6000) { await frame(); alive(token); }
    await sleep(token, 1000);
  }

  // ── the camera, moved the way a drag and a scroll would ──
  async function rotate(token, turn, ms) {
    var cam = Graph.camera(), t = Graph.controls().target, last = 0;
    var x0 = px, y0 = py;
    el.classList.add("down");
    await tween(token, ms, function (k) {
      var off = cam.position.clone().sub(t).applyAxisAngle(cam.up, -(k - last) * turn);
      cam.position.copy(t).add(off); cam.lookAt(t); last = k;
      px = x0 + Math.sin(k * Math.PI) * 30 + k * 220 - 110; py = y0 - Math.sin(k * Math.PI * 2) * 12; place();
    });
    el.classList.remove("down");
  }
  async function zoom(token, factor, ms) {
    var cam = Graph.camera(), t = Graph.controls().target, from = cam.position.clone().sub(t);
    await tween(token, ms, function (k) {
      cam.position.copy(t).add(from.clone().multiplyScalar(1 + (factor - 1) * k)); cam.lookAt(t);
    });
  }

  // ── one view ──
  async function show(i, token) {
    var v = VIEWS[i];
    document.querySelectorAll(".tour-hi").forEach(function (x) { x.classList.remove("tour-hi"); });
    var btn = document.querySelectorAll("#steps button")[v.step];
    var here = stage === v.step && !drill.length && !peek;
    if (!(v.study && here)) {
      var c = centre(btn);
      say(SAY.click + STAGES[v.step].name);
      await moveTo(token, c[0], c[1]);
      await click(token);
      btn.click();
      await sleep(token, 300);
      say("");
      await settled(token);
    }
    var m = middle();
    await moveTo(token, m[0] - 110, m[1]);
    say(SAY.rotate);
    await rotate(token, Math.PI * 0.42, 2400);
    say(SAY.zoomIn);
    await zoom(token, 0.62, 1300);
    await sleep(token, 500);
    say(SAY.zoomOut);
    await zoom(token, 1.45, 1200);
    say("");
    if (v.study) {
      var nodes = Graph.graphData().nodes;
      var n = nodes.find(function (x) { return x.g === "Study" && /CLEAR Outcomes/.test(x.n); }) ||
        nodes.find(function (x) { return x.g === "Study" && x.d.some(function (d) { return /form and precision passed/.test(d); }); });
      if (n && n.x !== undefined) {
        var s = Graph.graph2ScreenCoords(n.x, n.y, n.z);
        say(SAY.study);
        await moveTo(token, s.x, s.y);
        await click(token);
        focusNode(n);
        say("");
        await sleep(token, 900);
        var gate = [].slice.call(document.querySelectorAll("#detail *")).find(function (x) {
          return !x.children.length && /Quality gate/.test(x.textContent);
        });
        if (gate) {
          // the panel only: scrollIntoView would scroll the website around the frame too
          var panel = document.getElementById("detail"), pr = panel.getBoundingClientRect();
          panel.scrollTop += gate.getBoundingClientRect().top - pr.top - pr.height / 2;
          gate.classList.add("tour-hi");
          var g = centre(gate);
          await moveTo(token, g[0] - 40, g[1] + 4);
          say(SAY.gate);
          await sleep(token, 2600);
        }
      }
    } else if (v.tail === "overview") {
      var card = document.querySelector("#detail .kicker");
      if (card) {
        var o = centre(card);
        await moveTo(token, o[0], o[1] + 30);
        say(SAY.ranked);
        await sleep(token, 2200);
      }
    } else if (v.tail === "fit") {
      var f = centre(document.getElementById("fit"));
      say(SAY.fit);
      await moveTo(token, f[0], f[1]);
      await click(token);
      fitView(800);
      await sleep(token, 1200);
    }
    say("");
    await sleep(token, 600);
  }

  function post(msg) { if (parent !== window) parent.postMessage(msg, location.origin); }
  addEventListener("message", function (e) {
    if (e.origin !== location.origin || !e.data || !e.data.kb) return;
    var d = e.data;
    if (d.kb === "pause") paused = true;
    else if (d.kb === "play") paused = false;
    else if (d.kb === "view" && VIEWS[d.i]) {
      stopped = false; paused = false; el.style.opacity = 1;
      var token = ++run;
      show(d.i, token).then(function () { post({ kb: "done", i: d.i }); },
        function (err) { if (!(err instanceof Cancel)) { console.error(err); post({ kb: "done", i: d.i }); } });
    }
  });
  // The visitor takes over: the tour stops where it is and the graph is theirs.
  ["pointerdown", "wheel", "keydown", "touchstart"].forEach(function (type) {
    addEventListener(type, function (e) {
      if (!e.isTrusted || stopped) return;
      stopped = true; run++; el.style.opacity = 0; el.classList.remove("down");
      post({ kb: "user" });
    }, true);
  });
  (async function () {
    var t0 = performance.now();
    while (!Graph._fitted && performance.now() - t0 < 6000) await frame();
    post({ kb: "ready" });
  })();
})();
