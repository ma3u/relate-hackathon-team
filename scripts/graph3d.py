"""Builds an interactive 3D view of a health graph (3d-force-graph, WebGL).

Reads a Relate store with the `relate` CLI and writes one self-contained HTML
page with every node and relationship embedded: colored by label and grouped
into your data, codes, knowledge and the OMOP copy, with search, label filters
and a focus panel.

    python3 scripts/graph3d.py --db examples/health-graph/health.rl --out /tmp/graph3d/index.html
    python3 scripts/graph3d.py --db examples/health-graph/health.rl --out /tmp/graph3d/index.html --lang de
    scripts/health_vault.sh graph3d     # your real graph: built and served inside the vault

The page holds the values of the store it was built from. For a real graph,
write it only into the encrypted vault; this script refuses to write into the
repository.
"""
import argparse
import dataclasses
import json
import os
import shutil
import subprocess
import sys
import tempfile
from collections import Counter
from datetime import date
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
TEMPLATE = Path(__file__).with_name("graph3d.html")


def query(relate, db, statement):
    out = subprocess.run(
        [relate, "query", "-d", str(db), "--json", "--max-rows", "0", statement],
        check=True, capture_output=True, text=True).stdout
    return json.loads(out)["data"]


def num(v):
    if v is None:
        return ""
    return f"{v:g}" if isinstance(v, float) else str(v)


def recommendation_name(p):
    """'NVL 009 · 3-4 ⇑⇑ soll': the guideline, the box number and its grade. Norway numbers its units with
    long ids ('0006-0002-e388c7cd-…') and grades them 'sterk' (strong): 'HDIR hjerte-kar · e388c7cd sterk'."""
    register, number = p.get("register") or p.get("guidelineId") or "Guideline", p.get("number") or "?"
    if register.startswith("HDIR"):
        number = (number.split("-") + ["", "", ""])[2] or number
        return f"{register} · {number} {p.get('grade') or ''}".strip()
    grade = " ".join(x for x in (p.get("grade"), p.get("strength")) if x)
    return f"{register} · {number} {grade}".strip()


def recommendation_lines(p):
    """What a recommendation box says about itself, never its wording (that stays in the publisher's PDF)."""
    held = p.get("needsReview") is True
    direction = {"do": "Recommends doing it", "do not": "Recommends against it",
                 "open": "Open: it may be done"}.get(p.get("direction") or "",
                                                     "Statement, no grade" if p.get("type") == "statement" else "")
    page = p.get("printedPage") if p.get("printedPage") is not None else p.get("page")
    return [
        "Held back: a check failed, read it in the guideline" if held else direction,
        ", ".join(x for x in (f"Chapter {p['section']}" if p.get("section") else None,
                              f"page {num(page)}" if page is not None else None) if x),
        {"evidence": "Evidence-based", "consensus": "Expert consensus"}.get(p.get("basis") or "", ""),
        f"Consensus: {p['consensus']}" if p.get("consensus") else "",
        "Other societies dissent: see the guideline" if p.get("dissent") is True else "",
        p.get("status") or "",
        ", ".join(x for x in (p.get("guidelineTitle"),
                              f"version {p['guidelineVersion']}" if p.get("guidelineVersion") else None) if x),
    ]


def outside(value, comparator, low, high):
    """Whether a value is surely outside the lab's range, the rule of `flag` in DoctorLetter.swift: a printed
    "<5" or ">90" counts only where the bound settles it. "<0.3" against an upper limit of 0.1 may be anything
    below 0.3, so nobody can tell; "<5" under a lower limit of 5 is low."""
    c = (comparator or "").strip()
    if c in ("<", "<=", "≤"):
        return low is not None and value <= low
    if c in (">", ">=", "≥"):
        return high is not None and value >= high
    return (low is not None and value < low) or (high is not None and value > high)


def describe(label, p):
    """(group, name, detail lines) for one node."""
    if label == "Observation":
        device = p.get("sourceKind") == "device-weekly-mean"
        name = p.get("display") or p.get("loincDisplay") or p.get("code") or "Observation"
        value = f"{p.get('comparator') or ''}{num(p.get('valueQuantity'))} {p.get('unit') or ''}".strip()
        lines = [value, p.get("effectiveDate") or p.get("effectiveStart") or ""]
        if p.get("code"):
            lines.append(f"LOINC {p['code']}")
        if p.get("referenceLow") is not None or p.get("referenceHigh") is not None:
            lines.append(f"Lab range {num(p.get('referenceLow'))} – {num(p.get('referenceHigh'))}")
        elif p.get("referenceText"):
            lines.append(f"Lab range {p['referenceText']}")
        if p.get("taxonDisplay"):
            lines.append(p["taxonDisplay"])
        if p.get("sourceLine"):
            lines.append(f"Source {p['sourceLine']}")
        if p.get("duplicateOf"):
            lines.append("Also in another report")
        return ("Apple Watch week" if device else "Lab value"), name, lines
    if label == "DiagnosticReport":
        return label, p.get("title") or "Report", [p.get("effectiveDate") or "", p.get("performer") or ""]
    if label == "DocumentReference":
        return label, p.get("title") or "Document", [p.get("created") or ""]
    if label == "Provenance":
        return label, f"Provenance: {p.get('activity') or 'scan'}", [p.get("recorded") or ""]
    if label == "Organization":
        return label, p.get("name") or "Lab", []
    if label == "Patient":
        return label, "You", []
    if label == "LoincCode":
        return label, p.get("display") or p.get("code"), [f"LOINC {p.get('code')}"]
    if label == "NcbiTaxon":
        return label, p.get("display") or p.get("code"), [f"NCBI {p.get('code')}"]
    if label == "ReferenceRange":
        g = f"{num(p.get('guidelineLow'))} – {num(p.get('guidelineHigh'))} {p.get('ucum') or ''}"
        o = f"{num(p.get('optimalLow'))} – {num(p.get('optimalHigh'))}"
        lines = [f"Guideline {g}".strip(), f"Optimal {o}", p.get("sex") or "", p.get("sourceLabel") or "",
                 f"Valid from {p['validFrom']}" if p.get("validFrom") else ""]
        if p.get("validUntil"):
            lines.insert(0, f"Superseded on {p['validUntil']}: {p.get('supersededBy') or ''}".strip())
        return label, f"Range: {p.get('analyteKey') or p.get('loinc')}", lines
    if label == "HealthRisk":
        return label, p.get("name"), [p.get("description") or ""]
    if label == "RiskScore":
        return label, p.get("name"), [p.get("source") or ""]
    if label == "Knowledge":
        return label, "Knowledge layer", [p.get("rangesSource") or ""]
    if label == "Study":
        cit = p.get("citation") or ""
        # "ESC/EAS 2019 dyslipidaemia guidelines (Mach et al., ...)" -> the part before the brackets;
        # "Mantovani et al., Gut 2021;70:962" -> "Mantovani 2021"
        name = cit.split(" (")[0] if " (" in cit else \
            f"{cit.split(',')[0].replace(' et al.', '')} {p.get('year') or ''}".strip()
        # Two kinds of evidence: a study measured something, a guideline (or consensus) says what to do.
        return ("Guideline" if p.get("kind") == "guideline" else "Study"), name, [
            p.get("title") or "", p.get("citation") or "", p.get("design") or "",
            "Topics: " + ", ".join(p["topics"]) if p.get("topics") else "",
            f"PubMed {p['pmid']}" if p.get("pmid") else ""] + evidence_lines(p)
    if label == "GuidelineRecommendation":
        return "Recommendation", recommendation_name(p), recommendation_lines(p)
    if label == "ClinicalQuestion":  # German first: another country's answer only for a reason (issue #23)
        reasons = p.get("reasons") or []
        return "Question", p.get("topic") or p.get("id"), [
            p.get("title") or "", f"For {p['population']}" if p.get("population") else "",
            *[f"Other countries shown: {r}" for r in reasons],
            "" if reasons else "The German answer stands alone: no reason to look abroad"]
    # The anamnesis: protocols (validated questionnaires), their questions, SNOMED CT codes, your answers.
    if label in ("AnamnesisCategory", "AnamnesisProtocol", "Questionnaire"):
        return "Anamnesis protocol", p.get("name") or p.get("title") or label, [
            p.get("title") or "", p.get("source") or "", p.get("why") or p.get("description") or "",
            f"PubMed {p['pmid']}" if p.get("pmid") else ""]
    if label in ("ProtocolItem", "QuestionnaireItem"):
        return "Protocol question", p.get("text") or p.get("linkId"), [
            f"LOINC {p['loinc']}" if p.get("loinc") else "", f"SNOMED CT {p['snomed']}" if p.get("snomed") else "",
            "Options: " + ", ".join(p.get("labels") or []), f"Prefilled from {p['prefill']}" if p.get("prefill") else ""]
    if label == "SnomedCode":
        return "SNOMED code", p.get("display") or p.get("code"), [f"SNOMED CT {p.get('code')}",
                                                                  p.get("semanticTag") or ""]
    if label == "QuestionnaireResponse":
        what = p.get("protocol") or "anamnesis"
        score = f"score {num(p['score'])}" if p.get("score") is not None else ""
        return "Your answer", f"Your {what} answers", [p.get("authored") or "", score, p.get("band") or "",
                                                       p.get("meaning") or ""]
    if label == "Answer":
        return "Your answer", f"{p.get('linkId')}: {', '.join(p.get('labels') or []) or p.get('text') or ''}", [
            p.get("question") or "", p.get("authored") or "", f"Prefilled from {p['prefilled']}" if p.get("prefilled") else ""]
    if label == "ScoreResult":  # your value of a risk score; the score itself is the RiskScore it hangs on
        v = p.get("value")
        shown = num(round(float(v), 2)) if isinstance(v, (int, float)) else ""
        return label, f"Your result: {shown}" if shown else "Your result", [
            p.get("band") or "", p.get("note") or "", p.get("computedAt") or ""]
    if label == "OMOPPerson":
        return label, "OMOP person", []
    if label == "OMOPMeasurement":
        value = f"{num(p.get('valueAsNumber'))} {p.get('unitSourceValue') or ''}".strip()
        return label, p.get("measurementSourceValue") or "OMOP measurement", [value, p.get("measurementDate") or ""]
    return label, label, []


def evidence_lines(p):
    """A German guideline's validity and where it is behind; a study's status and appraisal (health_graph/evidence.py)."""
    lines = []
    if p.get("adoptedDate"):
        lines.append(f"{p.get('publisher') or ''} {p.get('guidelineClass') or ''}, version {p.get('version') or ''}".strip())
        valid = f"Adopted {p['adoptedDate']}, valid until {p.get('validUntil') or '?'}"
        if p.get("validity") == "partly-expired":
            valid += f"; parts expired on {p.get('earliestValidUntil')}"
        lines.append(valid)
        if p.get("evidenceMedianAge") is not None:
            lines.append(f"Cited evidence: median {num(p['evidenceMedianAge'])} years old on adoption, newest from "
                         f"{num(p.get('newestCitedYear'))}, {num(p.get('referencesCount'))} references")
        lines += [f"Behind: {c}" for c in p.get("currency") or []]
    if p.get("studyType"):
        reg = f" ({p['registryId']})" if p.get("registryId") else ""
        late = "; registered after it started" if p.get("registeredAfterStart") else ""
        lines.append(f"Study type: {p['studyType']}{reg}{late}")
    if p.get("publicationStatus"):
        status = p["publicationStatus"]
        lines.append(("Status: no retraction, correction or concern" if status == "ok" else f"Status: {status.upper()}")
                     + f" (PubMed, checked {p.get('statusCheckedAt')})")
    if p.get("gatePassed") is not None:
        if not p["gatePassed"]:
            lines.append("Quality gate: not passed (" + "; ".join(p.get("gateReasons") or []) + "), context only")
        elif p.get("gateStatus") == "provisional":
            lines.append("Quality gate: form and precision passed, set against a guideline provisionally ("
                         + "; ".join(p.get("gateOpen") or []) + ")")
        else:
            lines.append("Quality gate: passed, risk of bias judged by a person, may be set against a guideline")
        if p.get("gatePrecision"):
            lines.append(f"Precision: {p['gatePrecision']}")
    if p.get("appraisalVerdict"):
        lines += [f"Question: {p.get('appraisalQuestion')}", f"Verdict: {p['appraisalVerdict']}",
                  f"Certainty: {p.get('certainty')}",
                  "Checked by code: " + "; ".join(p.get("appraisalChecked") or []),
                  "Left to a person: " + "; ".join(p.get("appraisalOpen") or []),
                  f"Appraised {p.get('appraisedAt')}: {p.get('appraisalSource')}"]
    return lines


def build(nodes_in, links_in):
    by_id = {r["id"]: r for r in nodes_in}
    # LoincCode nodes often carry only the code: borrow the most common name of
    # the observations coded by it.
    names = {}
    for r in links_in:
        if r["type"] == "CODED_BY" and by_id[r["s"]]["label"] == "Observation":
            p = by_id[r["s"]]["p"]
            if n := p.get("loincDisplay") or p.get("display"):
                names.setdefault(r["t"], Counter())[n] += 1
    for r in nodes_in:
        if r["label"] == "LoincCode" and not r["p"].get("display") and r["id"] in names:
            r["p"]["display"] = names[r["id"]].most_common(1)[0][0]
    # ... and an observation without a name takes its code's.
    for r in links_in:
        o, c = by_id[r["s"]], by_id[r["t"]]
        if r["type"] == "CODED_BY" and o["label"] == "Observation" and c["label"] == "LoincCode":
            own = o["p"].get("display") or o["p"].get("loincDisplay")
            if (not own or own == o["p"].get("code")) and c["p"].get("display") not in (None, c["p"].get("code")):
                o["p"]["display"] = c["p"]["display"]

    # The first view shows the health risks: the risks and scores, their marker
    # codes, and the latest lab value on each marker.
    # (LoincCode)-[:MARKER_OF]->(HealthRisk) and (RiskScore)-[:USES]->(LoincCode): the code is the source of one
    # and the target of the other.
    markers = {r["s"] for r in links_in if r["type"] == "MARKER_OF"} | {r["t"] for r in links_in if r["type"] == "USES"}
    latest = {}  # LoincCode id -> newest lab Observation (duplicates count once)
    for r in links_in:
        if r["type"] != "CODED_BY" or r["t"] not in markers:
            continue
        o = by_id[r["s"]]
        p = o["p"]
        if o["label"] != "Observation" or p.get("sourceKind") == "device-weekly-mean" or p.get("duplicateOf"):
            continue
        best = latest.get(r["t"])
        if best is None or (p.get("effectiveDate") or "") > (best["p"].get("effectiveDate") or ""):
            latest[r["t"]] = o
    current = {o["id"] for o in latest.values()}

    # The lab behind each value, for the charts: its own performer, or its report's.
    report_lab = {r["t"]: by_id[r["s"]]["p"].get("performer") for r in links_in if r["type"] == "HAS_RESULT"}
    omop_code = {r["s"]: by_id[r["t"]]["p"] for r in links_in
                 if r["type"] == "CODED_BY" and by_id[r["s"]]["label"] == "OMOPMeasurement"}
    sex = None
    for r in nodes_in:
        if r["label"] == "OMOPPerson":
            sex = {8507: "male", 8532: "female"}.get(r["p"].get("genderConceptId"))

    # An answer can explain a value (creatine for creatinine, hard exercise before a sample):
    # the question lists the choices that do (anamnesis ITEMS "explains").
    item_of = {r["s"]: by_id[r["t"]]["p"] for r in links_in
               if r["type"] == "ANSWERS" and by_id[r["t"]]["label"] == "QuestionnaireItem"}

    nodes = []
    for r in nodes_in:
        group, name, lines = describe(r["label"], r["p"])
        node = {"id": r["id"], "g": group, "n": str(name), "d": [str(x) for x in lines if x]}
        p = r["p"]
        if r["label"] == "OMOPMeasurement":
            # Named like the value it mirrors (its LOINC code's name), dated for the time spiral.
            node["dt"] = p.get("measurementDate") or ""
            node["val"] = lines[0] if lines else ""
            code = omop_code.get(r["id"])
            if code and code.get("display") and code["display"] != code.get("code"):
                node["n"] = code["display"]
        if r["label"] == "Observation" and isinstance(p.get("valueQuantity"), (int, float)):
            node["v"] = p["valueQuantity"]
            node["u"] = p.get("unit") or ""
            if group == "Lab value":
                node["lab"] = p.get("performer") or report_lab.get(r["id"]) or ""
                if p.get("referenceLow") is not None:
                    node["rl"] = p["referenceLow"]
                if p.get("referenceHigh") is not None:
                    node["rh"] = p["referenceHigh"]
                if p.get("comparator"):
                    node["cmp"] = p["comparator"]
        if r["label"] == "HealthRisk":
            node["rid"] = p.get("id")
        if r["label"] == "Answer":
            node["lk"] = p.get("linkId") or ""
            node["ctx"] = p.get("context") or ""
            node["au"] = p.get("authored") or ""
            if set(p.get("codes") or []) & set(item_of.get(r["id"], {}).get("explains") or []):
                node["ex"] = 1
        if r["label"] == "Study":
            node["sid"] = p.get("id")
            node["year"] = p.get("year")
            node["topics"] = p.get("topics") or []
            node["url"] = p.get("url")
            node["pubmed"] = p.get("pubmedUrl")
            if p.get("publicationStatus"):
                node["ps"] = p["publicationStatus"]
            if p.get("validity"):
                node["gv"] = p["validity"]
        if r["label"] == "ClinicalQuestion":
            node["qid"] = p.get("id")
        if r["label"] == "GuidelineRecommendation":
            node["url"] = p.get("pdfUrl")
            node["gr"] = p.get("grade")
            if p.get("needsReview") is True:
                node["held"] = 1
        if r["label"] == "ReferenceRange":
            node["r"] = {k: p.get(f) for k, f in (("gl", "guidelineLow"), ("gh", "guidelineHigh"), ("ol", "optimalLow"),
                                                   ("oh", "optimalHigh"), ("u", "ucum"), ("sex", "sex"), ("src", "sourceLabel"),
                                                   ("from", "validFrom"), ("until", "validUntil"), ("y", "sourceYear"),
                                                   ("by", "supersededBy"))
                         if p.get(f) is not None}
        if r["id"] in markers:
            node["mk"] = 1
        if r["id"] in current:
            node["cur"] = 1
        if r["label"] == "Observation":
            p = r["p"]
            node["dt"] = p.get("effectiveDate") or p.get("effectiveStart") or ""
            node["val"] = lines[0]
            if p.get("duplicateOf"):
                node["dup"] = 1
            v, lo, hi = p.get("valueQuantity"), p.get("referenceLow"), p.get("referenceHigh")
            if group == "Lab value" and isinstance(v, (int, float)) and outside(v, p.get("comparator"), lo, hi):
                node["out"] = 1
                node["d"].insert(1, "Outside the lab's range")
        nodes.append(node)
    links = [{"source": r["s"], "target": r["t"], "t": r["type"], **({"p": r["p"]} if r.get("p") else {})}
             for r in links_in]
    return {"nodes": nodes, "links": links, "sex": sex}


def questions_for_me(relate, db, year):
    """Which clinical questions concern the person ("Also mich", health_graph/guidelines.py QUESTIONS_FOR_ME),
    for the page: the question nodes take their status from these rows."""
    sys.path.insert(0, str(ROOT))
    from health_graph.guidelines import QUESTIONS_FOR_ME
    return query(relate, db, QUESTIONS_FOR_ME.replace("$year", str(int(year))))


def seed_knowledge(db):
    """Brings the copy's knowledge layer up to date (studies, risk links), so the view shows the newest
    facts even before the app that wrote the store has seeded them. Only the copy is written.

    Also computes the published scores (SCORE2, eGFR, FIB-4, TyG, the lipids beyond LDL) with the shared
    engine in health_graph/risk.py, once for a non-smoker and once for a smoker: the page asks."""
    try:
        sys.path.insert(0, str(ROOT))
        from health_graph import anamnesis, knowledge, protocols, risk, store
    except ImportError as e:  # relate-db not installed for this Python
        print(f"graph3d: knowledge layer left as stored ({e}); run with the repo's .venv to refresh it",
              file=sys.stderr)
        return {}
    conn = store.connect(str(db))
    try:
        if counts := knowledge.seed(conn):
            print(f"graph3d: refreshed the knowledge layer in the copy: {counts}", file=sys.stderr)
        protocols.seed(conn)  # the anamnesis protocols, their questions and SNOMED codes
        p = next(iter(conn.execute("MATCH (p:Patient) RETURN p.birthYear AS y, p.gender AS g")), None)
        birth, sex = (p["y"], p["g"]) if p else (None, None)
        age = risk.TODAY.year - birth if birth else None
        return {"birthYear": birth, "age": age, "gender": sex, "region": "moderate",
                "protocols": protocols.plan(conn, today=date.today().isoformat()),
                "anamnesis": anamnesis.plan(conn, today=date.today().isoformat()),
                "scores": {k: [dataclasses.asdict(x) for x in risk.compute_scores(conn, age, sex, smoker, "moderate")]
                           for k, smoker in (("nonsmoker", False), ("smoker", True))}}
    finally:
        conn.close()


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--db", required=True, help="Relate store (.rl)")
    ap.add_argument("--out", required=True, help="HTML page to write (outside this repository)")
    ap.add_argument("--relate", default=os.environ.get("RELATE_BIN") or shutil.which("relate") or "relate")
    ap.add_argument("--lang", choices=["en", "de"], default="en",
                    help="the page's interface language (the data from the graph stays as it is); ?lang= in the URL overrides it")
    a = ap.parse_args()

    out = Path(a.out).expanduser().resolve()
    if out.is_relative_to(ROOT):
        sys.exit(f"graph3d: refusing to write {out}: the page embeds health data, keep it out of the repository")

    # Read a copy next to the output: an open reader, even a read-only one,
    # would keep a running receiver or app from writing to the store.
    out.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=out.parent, prefix=".graph3d-") as tmp:
        db = Path(tmp) / "store.rl"
        src = Path(a.db).expanduser()
        (shutil.copytree if src.is_dir() else shutil.copy2)(src, db)
        personal = seed_knowledge(db)
        personal["questions"] = questions_for_me(a.relate, db, date.today().year)
        # LabName nodes (the printed names behind the vector search, health_graph/labnames.py) are
        # vocabulary, not the person's graph: left out, with their 256-number embeddings.
        nodes = query(a.relate, db, "MATCH (n) WHERE NOT n:LabName "
                                    "RETURN id(n) AS id, labels(n)[0] AS label, properties(n) AS p")
        links = query(a.relate, db, "MATCH (a)-[r]->(b) WHERE type(r) <> 'NAMES' "
                                    "RETURN id(a) AS s, id(b) AS t, type(r) AS type, "
                                    "CASE WHEN type(r) IN ['RAISES_RISK_OF', 'DISAGREES_WITH', 'AFTER_CUTOFF_OF'] THEN properties(r) END AS p")

    data = build(nodes, links)
    data.update(personal)
    data["sex"] = data["sex"] or personal.get("gender")
    data["today"] = date.today().isoformat()
    data["lang"] = a.lang
    page = TEMPLATE.read_text().replace(
        "/*DATA*/null", json.dumps(data, ensure_ascii=False, separators=(",", ":")).replace("</", "<\\/"))
    out.write_text(page)
    out.chmod(0o600)
    print(f"graph3d: {len(data['nodes'])} nodes, {len(data['links'])} relationships -> {out}", file=sys.stderr)


if __name__ == "__main__":
    main()
