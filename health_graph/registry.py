"""Checks the registry facts in evidence.REGISTRY against ClinicalTrials.gov (issue #34).

What kind of study a paper reports (a clinical trial with its phase, or an observational study),
whether it was randomised and blinded, and whether it was registered before it started: the graph
takes these from the trial registry, not from the title. They are kept in evidence.REGISTRY so the
knowledge layer builds offline; this module reads the registry again and names every difference,
so a stale or mistyped fact is found, not trusted.

    python -m health_graph registry          one line per trial, exit 1 on a difference

ClinicalTrials.gov API v2, one study per request: /api/v2/studies/{NCT}?fields=...
(https://clinicaltrials.gov/data-api/api). Only public registry data is read.
"""
from __future__ import annotations

import json
import urllib.parse
import urllib.request

from . import evidence

API = "https://clinicaltrials.gov/api/v2/studies/"
USER_AGENT = "Klarbefund-registry-check/1.0 (+https://github.com/ma3u/relate-hackathon-team)"
FIELDS = ",".join([
    "protocolSection.designModule.studyType",
    "protocolSection.designModule.phases",
    "protocolSection.designModule.designInfo.allocation",
    "protocolSection.designModule.designInfo.maskingInfo.masking",
    "protocolSection.statusModule.studyFirstSubmitDate",
    "protocolSection.statusModule.startDateStruct",
])
NAMES = ("registry ID", "study type", "phase", "allocation", "masking", "first submitted", "start")


def _fetch(nct: str) -> dict:
    url = API + urllib.parse.quote(nct) + "?" + urllib.parse.urlencode({"fields": FIELDS})
    req = urllib.request.Request(url, headers={"User-Agent": USER_AGENT, "Accept": "application/json"})
    with urllib.request.urlopen(req, timeout=20) as r:
        return json.load(r)


def facts(study: dict, nct: str) -> tuple:
    """The registry record in evidence.REGISTRY's shape: (ID, type, phase, allocation, masking, submitted, start)."""
    p = study.get("protocolSection", {})
    design, status = p.get("designModule", {}), p.get("statusModule", {})
    phases = design.get("phases") or []
    info = design.get("designInfo", {})
    return (nct, design.get("studyType"), "/".join(phases) if phases else None, info.get("allocation"),
            info.get("maskingInfo", {}).get("masking"), status.get("studyFirstSubmitDate"),
            status.get("startDateStruct", {}).get("date"))


def differences(st_id: str, live: tuple) -> list[str]:
    """What evidence.REGISTRY says differently from the registry; empty when they agree."""
    kept = evidence.REGISTRY[st_id]
    return [f"{name}: graph {a!r}, registry {b!r}" for name, a, b in zip(NAMES, kept, live) if a != b]


def check(fetch=None) -> list[dict]:
    """One row per registered study: its differences, or the error that kept it from being read."""
    fetch = fetch or _fetch
    rows = []
    for st_id, kept in evidence.REGISTRY.items():
        try:
            live = facts(fetch(kept[0]), kept[0])
        except (OSError, ValueError) as e:  # network, TLS, HTTP and JSON errors
            rows.append({"study": st_id, "registryId": kept[0], "error": str(e) or type(e).__name__})
            continue
        rows.append({"study": st_id, "registryId": kept[0], "differences": differences(st_id, live),
                     "studyType": evidence.study_type(st_id)["studyType"]})
    return rows


def report(rows: list[dict]) -> tuple[str, int]:
    """Text for the terminal and the exit code: 0 all agree, 1 a difference, 2 a study not read."""
    lines = []
    for r in rows:
        if r.get("error"):
            lines.append(f"NOT READ   {r['study']} ({r['registryId']}): {r['error']}")
        elif r["differences"]:
            lines.append(f"DIFFERENT  {r['study']} ({r['registryId']}): " + "; ".join(r["differences"]))
        else:
            lines.append(f"same       {r['study']} ({r['registryId']}): {r['studyType']}")
    lines.append(f"Checked against ClinicalTrials.gov; the graph's facts were read on {evidence.REGISTRY_CHECKED}.")
    code = 1 if any(r.get("differences") for r in rows) else 2 if any(r.get("error") for r in rows) else 0
    return "\n".join(lines), code
