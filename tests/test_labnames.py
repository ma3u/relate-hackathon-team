"""Printed lab names -> LOINC codes by vector search in Relate (health_graph/labnames.py)."""
import subprocess
import sys
from pathlib import Path

import pytest

from health_graph import fhir, knowledge, labnames, store

ROOT = Path(__file__).resolve().parents[1]
BUNDLES = sorted((ROOT / "fixtures" / "fhir").glob("*.json"))

# Names as German and English lab reports print them, none of them written exactly so in
# labnames.NAMES (abbreviated, reordered, with specimen or method notes), and the code they
# mean. Every code is in the knowledge layer (reference ranges or marker links).
VARIANTS = [
    ("Chol. ges.", "2093-3"),                    # total cholesterol, abbreviated
    ("Gesamtcholesterin i.S.", "2093-3"),        # "im Serum"
    ("Cholesterin, gesamt", "2093-3"),
    ("LDL-Chol. (berechnet)", "13457-7"),        # LDL calculated (Friedewald), not measured
    ("LDL Cholesterol direct", "2089-1"),
    ("HDL-Cholesterin i.S.", "2085-9"),
    ("Triglyzeride (nüchtern)", "2571-8"),
    ("HbA1c (IFCC)", "59261-8"),                 # mmol/mol
    ("Hämoglobin A1c (DCCT)", "4548-4"),         # %
    ("Kreatinin i.S.", "2160-0"),
    ("Creatinine serum", "2160-0"),
    ("Kreatinin im Spontanurin", "14683-7"),     # urine, not serum
    ("eGFR nach CKD-EPI", "62238-1"),
    ("GFR, geschätzt (CKD-EPI)", "62238-1"),
    ("ALAT/GPT", "1742-6"),
    ("GOT/ASAT", "1920-8"),
    ("gamma-Glutamyl-Transferase", "2324-2"),
    ("TSH (basal)", "3016-3"),
    ("Ferritin i.S.", "2276-4"),
    ("25-OH-Vitamin D3", "62292-8"),
    ("Apolipoprotein B100", "1884-6"),
    ("Lipoprotein(a)", "10835-7"),
    ("Nüchtern-Glucose", "1558-6"),
    ("Harnsaeure", "3084-1"),
    ("NT-pro BNP", "33762-6"),
    ("Alkal. Phosphatase", "6768-6"),
]
UNRELATED = ["Steuerberater", "Hausnummer 12", "Parkplatz", "Akkermansia muciniphila", "Rechnungsbetrag"]


@pytest.fixture(scope="module")
def conn(tmp_path_factory):
    path = tmp_path_factory.mktemp("labnames") / "health.rl"
    c = store.connect(path)
    store.init_schema(c)
    for b in BUNDLES:
        store.import_report(c, fhir.parse_bundle(fhir.load_bundle(b)))
    knowledge.seed(c)
    labnames.seed(c)
    yield c
    c.close()


# ── the embedding (no database) ──────────────────────────────────────────────

def test_embedding_is_deterministic_and_documented():
    a, b = labnames.embed("Gesamtcholesterin"), labnames.embed("Gesamtcholesterin")
    assert a == b and len(a) == labnames.DIMS == 256
    assert abs(sum(x * x for x in a) - 1) < 1e-4  # L2-normalised (rounded to 6 decimals)
    # the steps in the module docstring, by hand: FNV-1a 32 of each trigram, modulo 256
    assert labnames.fnv1a32(b"") == 0x811C9DC5 and labnames.fnv1a32(b"a") == 0xE40C292C
    assert labnames.trigrams("Lp(a)") == [" lp", "lp ", " a "]
    v = [0.0] * 256
    for g in labnames.trigrams("Chol. ges."):
        v[labnames.fnv1a32(g.encode()) % 256] += 1
    norm = sum(x * x for x in v) ** 0.5
    assert labnames.embed("Chol. ges.") == [round(x / norm, 6) for x in v]
    # pinned, so a Swift, Kotlin or C# port can check itself against the same numbers
    nz = [(i, x) for i, x in enumerate(labnames.embed("TSH")) if x]
    assert nz == sorted(nz) and len(nz) == 3 and all(x == 0.57735 for _, x in nz)
    assert [i for i, _ in nz] == sorted(labnames.fnv1a32(g.encode()) % 256 for g in (" ts", "tsh", "sh "))


def test_normalize_folds_umlauts_and_punctuation():
    assert labnames.normalize("Nüchtern-Glukose") == "nuechtern glukose"
    assert labnames.normalize("γ-GT (µg/l)") == "g gt ug l"
    assert labnames.normalize("Harnsäure") == labnames.normalize("HARNSAEURE")
    assert labnames.normalize("Créatinine") == "creatinine"
    assert labnames.embed("...") == [0.0] * 256


def test_vocabulary_only_uses_codes_the_repo_knows():
    ranges = {r["loinc"] for r in knowledge.reference_ranges() if r.get("loinc")}
    knowledge_codes = ranges | {r["loinc"] for r in knowledge._marker_rows()} | \
        {c for s in knowledge.RISK_SCORES for c in s["uses"]} | {r["code"] for r in knowledge._examines_rows()}
    for _, want in VARIANTS:
        assert want in knowledge_codes, want
    assert set(labnames.LOINC_NAMES) >= set(labnames.NAMES)
    assert ("LDL cholesterol", "2089-1", "anamnesis") in labnames.vocabulary()
    assert ("Gesamtcholesterin", "2093-3", "anamnesis-de") in labnames.vocabulary()


# ── in Relate, through the vector index ─────────────────────────────────────

def test_seed_builds_a_vector_index_and_links_names_to_known_codes(conn):
    idx = [dict(r) for r in conn.execute("SHOW INDEXES YIELD name, type WHERE type = 'VECTOR' RETURN name, type")]
    assert idx == [{"name": labnames.INDEX, "type": "VECTOR"}]
    orphans = conn.execute("MATCH (ln:LabName) WHERE NOT (ln)-[:NAMES]->(:LoincCode) RETURN count(ln) AS n")
    assert orphans.single()["n"] == 0
    # every name printed on a report is a LabName too, with the code it carried
    printed = [(r["d"], r["c"]) for r in conn.execute(
        "MATCH (o:Observation)-[:CODED_BY]->(lc:LoincCode) RETURN DISTINCT o.display AS d, lc.code AS c")]
    assert printed
    for display, code in printed:
        found = conn.execute("MATCH (:LabName {id: $id})-[:NAMES]->(:LoincCode {code: $code}) RETURN count(*) AS n",
                             {"id": f"{labnames.normalize(display)}|{code}", "code": code}).single()["n"]
        assert found == 1, display
    n = conn.execute("MATCH (ln:LabName) RETURN count(ln) AS n").single()["n"]
    again = labnames.seed(conn)
    assert again["labNames"] == n and again["prunedLabNames"] == 0  # idempotent
    # no codes invented: 33863-2 (cystatin C) is not in this graph, so its name is left out
    assert conn.execute("MATCH (lc:LoincCode {code: '33863-2'}) RETURN count(lc) AS n").single()["n"] == 0
    assert conn.execute("MATCH (ln:LabName {normalized: 'cystatin c'}) RETURN count(ln) AS n").single()["n"] == 0


@pytest.mark.parametrize("name,code", VARIANTS)
def test_printed_name_variant_finds_its_loinc_first(conn, name, code):
    top = labnames.match(conn, name, k=3)
    assert top[0]["loinc"] == code, (name, top)
    assert top[0]["confident"], (name, top[0])


def test_unrelated_text_scores_low(conn):
    for text in UNRELATED:
        top = labnames.match(conn, text, k=1)
        assert top[0]["score"] < labnames.CONFIDENT and not top[0]["confident"], (text, top)
    assert labnames.match(conn, "--", k=3) == []


def test_index_agrees_with_brute_force_cosine(conn):
    """The vector index (HNSW) and an exact scan over every LabName give the same best code."""
    scan = """
    MATCH (ln:LabName)-[:NAMES]->(lc:LoincCode)
    RETURN lc.code AS code, max(vector.similarity.cosine(ln.embedding, $e)) AS s ORDER BY s DESC, code LIMIT 1
    """
    for name, _ in VARIANTS:
        best = conn.execute(scan, {"e": labnames.embed(name)}).single()
        top = labnames.match(conn, name, k=1)[0]
        assert best["code"] == top["loinc"] and abs((2 * best["s"] - 1) - top["score"]) < 1e-3, name


def test_match_shows_what_the_graph_knows_about_the_code(conn):
    top = labnames.match(conn, "LDL-Chol.", k=1)[0]
    assert top["loinc"] == "2089-1" and top["values"] == 3  # each report's LDL, copies counted once
    assert top["ranges"] >= 1 and top["risks"] == ["cardiovascular"]
    assert top["display"] == "Cholesterol in LDL [Mass/volume] in Serum or Plasma"


def test_unit_picks_the_code_for_that_unit(conn):
    mmol = labnames.match(conn, "LDL-Cholesterin", k=1, unit="mmol/l")[0]
    assert mmol["loinc"] == "22748-8" and mmol["unitCodeFor"] == "2089-1"
    assert "[Moles/volume]" in mmol["display"] and mmol["values"] == 0  # facts of the swapped code
    mg = labnames.match(conn, "LDL-Cholesterin", k=1, unit="mg/dL")[0]
    assert mg["loinc"] == "2089-1" and "unitCodeFor" not in mg
    assert labnames.match(conn, "HbA1c", k=1, unit="mmol/mol")[0]["loinc"] == "59261-8"


def test_cli_match_name(conn, tmp_path):
    path = tmp_path / "cli.rl"
    run = lambda *a: subprocess.run([sys.executable, "-m", "health_graph", *a], cwd=ROOT,
                                    capture_output=True, text=True)
    assert run("import", "--db", str(path), *map(str, BUNDLES)).returncode == 0
    out = run("knowledge", "--db", str(path))
    assert out.returncode == 0 and "lab names:" in out.stdout
    out = run("match-name", "--db", str(path), "-k", "2", "GPT (ALAT)")
    assert out.returncode == 0 and "1742-6" in out.stdout.splitlines()[4]
    assert run("match-name", "--db", str(path), "Steuerberater").returncode == 1  # nothing confident
