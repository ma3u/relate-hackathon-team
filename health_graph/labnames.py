"""Printed lab names to LOINC codes, by vector search in Relate.

Labs print one test under many names: "Cholesterin gesamt", "Chol. ges.",
"Gesamtcholesterin", "Total cholesterol"; "GPT (ALAT)"; "Kreatinin i.S.". A
scanned value whose name is not recognised gets no LOINC code, and then none of
the knowledge layer (ranges, risks, scores, studies) reaches it. This module
keeps every name the graph knows for a code as a `LabName` node with an
embedding, and finds the codes nearest to a new name with Relate's vector index:

    (:LabName {id, text, normalized, source, embedding})-[:NAMES]->(:LoincCode)
    CREATE VECTOR INDEX lab_name_embedding ... (256 dimensions, cosine)
    CALL db.index.vector.queryNodes('lab_name_embedding', k, $embedding)

The embedding is not a language model: it is hashed character trigrams, so it
runs offline, needs no download, gives the same vector on every machine, and
can be written again in Swift, Kotlin or C# from `embed()` alone:

1. `normalize`: lower case; ä ö ü ß µ γ to ae oe ue ss u g; other accents
   dropped (NFKD); every character other than a-z and 0-9 becomes a space;
   runs of spaces become one, trimmed.
2. Each word w becomes " w " and contributes its character trigrams
   (" w " for a one-letter word is one trigram).
3. Each trigram's UTF-8 bytes are hashed with 32-bit FNV-1a; the bucket is the
   hash modulo 256, and the bucket counts how often its trigrams occur.
4. The vector is divided by its length (L2) and rounded to 6 decimals; an
   empty name gives the zero vector.

Relate's cosine score is rebounded to [0, 1] (0.5 = nothing in common); the
match reports the plain cosine, 2 * score - 1, which is 0 for nothing in common
and 1 for the same trigrams. Below `CONFIDENT` a match is a suggestion for the
person to confirm, never a code set on its own.

Where the names come from: `NAMES` below (German and English names as labs
print them, after Klarbefund's Android AnalyteDictionary.kt, which reads OCR
lines), the LOINC long names (`LOINC_NAMES`, from tx.fhir.org), the anamnesis
groups in English and German (anamnesis.GROUPS, german.ANAMNESIS), and every
coded Observation's printed `display` in the store. A name is linked only to a
LoincCode the graph already has (knowledge layer or data): this maps names, it
never invents codes.
"""
from __future__ import annotations

import re
import unicodedata

DIMS = 256
CONFIDENT = 0.6  # plain cosine at or above which a match is called confident
INDEX = "lab_name_embedding"

SCHEMA = [
    "CREATE CONSTRAINT lab_name_id IF NOT EXISTS FOR (n:LabName) REQUIRE n.id IS UNIQUE",
    f"CREATE VECTOR INDEX {INDEX} IF NOT EXISTS FOR (n:LabName) ON (n.embedding) "
    f"OPTIONS {{indexConfig: {{`vector.dimensions`: {DIMS}, `vector.similarity_function`: 'cosine'}}}}",
]

_FOLD = {"ä": "ae", "ö": "oe", "ü": "ue", "ß": "ss", "µ": "u", "μ": "u", "γ": "g"}


def normalize(text: str) -> str:
    s = "".join(_FOLD.get(ch, ch) for ch in (text or "").lower())
    s = "".join(ch for ch in unicodedata.normalize("NFKD", s) if not unicodedata.combining(ch))
    return " ".join(re.sub(r"[^a-z0-9]+", " ", s).split())


def trigrams(text: str) -> list[str]:
    out = []
    for word in normalize(text).split():
        padded = f" {word} "
        out += [padded[i:i + 3] for i in range(len(padded) - 2)]
    return out


def fnv1a32(data: bytes) -> int:
    h = 0x811C9DC5
    for b in data:
        h = ((h ^ b) * 0x01000193) & 0xFFFFFFFF
    return h


def embed(text: str) -> list[float]:
    """The name's vector: hashed character trigrams, L2-normalised, rounded to 6 decimals."""
    v = [0.0] * DIMS
    for g in trigrams(text):
        v[fnv1a32(g.encode("utf-8")) % DIMS] += 1.0
    norm = sum(x * x for x in v) ** 0.5
    return [round(x / norm, 6) for x in v] if norm else v


def cosine(a: list[float], b: list[float]) -> float:
    na, nb = sum(x * x for x in a) ** 0.5, sum(x * x for x in b) ** 0.5
    return sum(x * y for x, y in zip(a, b)) / (na * nb) if na and nb else 0.0


# ── the names ────────────────────────────────────────────────────────────────
# German and English names as laboratories print them, by LOINC code. The code
# is the one for the unit the name is usually printed in (mg/dL, %); a molar
# unit has a sibling code with the same ReferenceRange analyteKey, which
# `match(..., unit=...)` follows.
NAMES: dict[str, list[str]] = {
    "2093-3": ["Cholesterin", "Cholesterin gesamt", "Gesamtcholesterin", "Gesamt-Cholesterin", "Gesamt-Chol.",
               "Cholesterol", "Total cholesterol", "Cholesterol, total"],
    "2089-1": ["LDL-Cholesterin", "LDL-Chol.", "LDL-C", "LDL", "LDL-Cholesterin direkt", "LDL cholesterol",
               "LDL cholesterol, direct"],
    "13457-7": ["LDL-Cholesterin berechnet", "LDL-Cholesterin (Friedewald)", "LDL berechnet",
                "LDL cholesterol, calculated", "Calculated LDL"],
    "2085-9": ["HDL-Cholesterin", "HDL-Chol.", "HDL-C", "HDL", "HDL cholesterol"],
    "43396-1": ["Non-HDL-Cholesterin", "Nicht-HDL-Cholesterin", "Non-HDL-C", "Non-HDL cholesterol"],
    "2571-8": ["Triglyceride", "Triglyzeride", "Triglycerides", "TG", "Neutralfette"],
    "1884-6": ["Apolipoprotein B", "Apo B", "ApoB", "Apo B-100", "Apolipoprotein B-100"],
    "1869-7": ["Apolipoprotein A1", "Apo A1", "ApoA-I", "Apolipoprotein A-I"],
    "10835-7": ["Lipoprotein (a)", "Lipoprotein a", "Lp(a)", "Lipoprotein little a"],
    "4548-4": ["HbA1c", "Hämoglobin A1c", "HbA1c (DCCT)", "HbA1c in %", "Glykohämoglobin", "Glykiertes Hämoglobin",
               "Glycated haemoglobin", "Glycohemoglobin", "Langzeitzucker"],
    "59261-8": ["HbA1c (IFCC)", "HbA1c IFCC in mmol/mol", "HbA1c mmol/mol"],
    "2345-7": ["Glucose", "Glukose", "Blutzucker", "Glucose im Serum", "Glucose (Plasma)", "Blood glucose"],
    "1558-6": ["Nüchternglucose", "Nüchternglukose", "Glucose nüchtern", "Nüchternblutzucker", "Fasting glucose",
               "Fasting plasma glucose"],
    "33762-6": ["NT-proBNP", "NT-pro-BNP", "N-terminales pro-BNP", "N-terminal pro-BNP"],
    "2276-4": ["Ferritin", "Serum-Ferritin", "Ferritin im Serum"],
    "30522-7": ["hs-CRP", "CRP hochsensitiv", "CRP (hochsensitiv)", "CRP ultrasensitiv", "High-sensitivity CRP"],
    "1988-5": ["CRP", "C-reaktives Protein", "C-reactive protein", "CRP quantitativ"],
    "1920-8": ["AST", "ASAT", "GOT", "GOT (ASAT)", "AST (GOT)", "Aspartat-Aminotransferase",
               "Aspartate aminotransferase"],
    "1742-6": ["ALT", "ALAT", "GPT", "GPT (ALAT)", "ALT (GPT)", "Alanin-Aminotransferase",
               "Alanine aminotransferase"],
    "2324-2": ["GGT", "Gamma-GT", "γ-GT", "Gamma-Glutamyltransferase", "Gamma-glutamyl transferase"],
    "6768-6": ["Alkalische Phosphatase", "AP", "Alkaline phosphatase", "ALP"],
    "2532-0": ["LDH", "Laktatdehydrogenase", "Lactate dehydrogenase"],
    "1975-2": ["Bilirubin gesamt", "Gesamt-Bilirubin", "Bilirubin, total", "Total bilirubin"],
    "2160-0": ["Kreatinin", "Creatinin", "Kreatinin im Serum", "Serum-Kreatinin", "Creatinine",
               "Creatinine, serum"],
    "62238-1": ["eGFR", "eGFR (CKD-EPI)", "GFR nach CKD-EPI", "geschätzte GFR", "Glomeruläre Filtrationsrate",
                "Estimated GFR"],
    "3091-6": ["Harnstoff", "Urea"],
    "3084-1": ["Harnsäure", "Urat", "Uric acid"],
    "3016-3": ["TSH", "TSH basal", "Thyreotropin", "Thyrotropin", "Thyroid stimulating hormone"],
    "62292-8": ["Vitamin D", "25-OH-Vitamin D", "25-Hydroxy-Vitamin D", "25(OH)D", "Vitamin D3 (25-OH)",
                "Calcidiol", "25-hydroxyvitamin D"],
    "2132-9": ["Vitamin B12", "Cobalamin", "Vit. B12"],
    "2284-8": ["Folsäure", "Folat", "Folate", "Folic acid"],
    "718-7": ["Hämoglobin", "Hb", "Haemoglobin", "Hemoglobin"],
    "4544-3": ["Hämatokrit", "Hkt", "Hematocrit", "HCT"],
    "6690-2": ["Leukozyten", "Leukos", "WBC", "White blood cells"],
    "789-8": ["Erythrozyten", "Erys", "RBC", "Red blood cells"],
    "777-3": ["Thrombozyten", "Thrombos", "Platelets", "PLT", "Platelet count"],
    "787-2": ["MCV", "Mittleres Erythrozytenvolumen"],
    "785-6": ["MCH", "Mittleres korpuskuläres Hämoglobin"],
    "786-4": ["MCHC", "Mittlere korpuskuläre Hämoglobinkonzentration"],
    "1751-7": ["Albumin", "Serumalbumin", "Albumin im Serum"],
    "2885-2": ["Gesamteiweiß", "Eiweiß gesamt", "Gesamtprotein", "Total protein"],
    "2823-3": ["Kalium", "Potassium", "K+"],
    "2951-2": ["Natrium", "Sodium", "Na+"],
    "17861-6": ["Calcium", "Kalzium", "Calcium gesamt"],
    "2601-3": ["Magnesium"],
    "2498-4": ["Eisen", "Serum-Eisen", "Iron"],
    "2502-3": ["Transferrinsättigung", "Transferrin saturation", "TSAT"],
    "13965-9": ["Homocystein", "Homocysteine"],
    "8480-6": ["Blutdruck systolisch", "Systolischer Blutdruck", "RR systolisch", "Systolic blood pressure"],
    "8462-4": ["Blutdruck diastolisch", "Diastolischer Blutdruck", "RR diastolisch", "Diastolic blood pressure"],
    "29463-7": ["Körpergewicht", "Gewicht", "Body weight", "Weight"],
    "39156-5": ["BMI", "Body-Mass-Index", "Body mass index"],
    "8280-0": ["Taillenumfang", "Bauchumfang", "Waist circumference"],
    "1754-1": ["Albumin im Urin", "Urin-Albumin", "Albumin (Urin)", "Urine albumin"],
    "14957-5": ["Mikroalbumin (Urin)", "Mikroalbumin im Urin", "Microalbumin, urine"],
    "14683-7": ["Kreatinin im Urin", "Urin-Kreatinin", "Kreatinin (Urin)", "Urine creatinine"],
    "9318-7": ["Albumin/Kreatinin-Quotient", "Albumin-Kreatinin-Ratio (Urin)", "UACR",
               "Urine albumin/creatinine ratio"],
    "33863-2": ["Cystatin C"],
}

# LOINC long names (tx.fhir.org, CodeSystem/$lookup), for the codes above.
LOINC_NAMES = {
    "2093-3": "Cholesterol [Mass/volume] in Serum or Plasma",
    "2089-1": "Cholesterol in LDL [Mass/volume] in Serum or Plasma",
    "13457-7": "Cholesterol in LDL [Mass/volume] in Serum or Plasma by calculation",
    "2085-9": "Cholesterol in HDL [Mass/volume] in Serum or Plasma",
    "43396-1": "Cholesterol non HDL [Mass/volume] in Serum or Plasma",
    "2571-8": "Triglyceride [Mass/volume] in Serum or Plasma",
    "1884-6": "Apolipoprotein B [Mass/volume] in Serum or Plasma",
    "1869-7": "Apolipoprotein A-I [Mass/volume] in Serum or Plasma",
    "10835-7": "Lipoprotein a [Mass/volume] in Serum or Plasma",
    "4548-4": "Hemoglobin A1c/Hemoglobin.total in Blood",
    "59261-8": "Hemoglobin A1c/Hemoglobin.total standardized per IFCC-RMP for CDT in Blood",
    "2345-7": "Glucose [Mass/volume] in Serum or Plasma",
    "1558-6": "Fasting glucose [Mass/volume] in Serum or Plasma",
    "33762-6": "Natriuretic peptide.B prohormone N-Terminal [Mass/volume] in Serum or Plasma",
    "2276-4": "Ferritin [Mass/volume] in Serum or Plasma",
    "30522-7": "C reactive protein [Mass/volume] in Serum or Plasma by High sensitivity method",
    "1988-5": "C reactive protein [Mass/volume] in Serum or Plasma",
    "1920-8": "Aspartate aminotransferase [Enzymatic activity/volume] in Serum or Plasma",
    "1742-6": "Alanine aminotransferase [Enzymatic activity/volume] in Serum or Plasma",
    "2324-2": "Gamma glutamyl transferase [Enzymatic activity/volume] in Serum or Plasma",
    "6768-6": "Alkaline phosphatase [Enzymatic activity/volume] in Serum or Plasma",
    "2532-0": "Lactate dehydrogenase [Enzymatic activity/volume] in Serum or Plasma",
    "1975-2": "Bilirubin.total [Mass/volume] in Serum or Plasma",
    "2160-0": "Creatinine [Mass/volume] in Serum or Plasma",
    "62238-1": "Glomerular filtration rate [Volume Rate/Area] in Serum, Plasma or Blood by Creatinine-based "
               "formula (CKD-EPI)/1.73 sq M",
    "3091-6": "Urea [Mass/volume] in Serum or Plasma",
    "3084-1": "Urate [Mass/volume] in Serum or Plasma",
    "3016-3": "Thyrotropin [Units/volume] in Serum or Plasma",
    "62292-8": "25-Hydroxyvitamin D3+25-Hydroxyvitamin D2 [Mass/volume] in Serum or Plasma",
    "2132-9": "Cobalamin (Vitamin B12) [Mass/volume] in Serum or Plasma",
    "2284-8": "Folate [Mass/volume] in Serum or Plasma",
    "718-7": "Hemoglobin [Mass/volume] in Blood",
    "4544-3": "Hematocrit [Volume Fraction] of Blood by Automated count",
    "6690-2": "Leukocytes [#/volume] in Blood by Automated count",
    "789-8": "Erythrocytes [#/volume] in Blood by Automated count",
    "777-3": "Platelets [#/volume] in Blood by Automated count",
    "787-2": "MCV [Entitic mean volume] in Red Blood Cells by Automated count",
    "785-6": "MCH [Entitic mass] by Automated count",
    "786-4": "MCHC [Entitic Mass/volume] in Red Blood Cells by Automated count",
    "1751-7": "Albumin [Mass/volume] in Serum or Plasma",
    "2885-2": "Protein [Mass/volume] in Serum or Plasma",
    "2823-3": "Potassium [Moles/volume] in Serum or Plasma",
    "2951-2": "Sodium [Moles/volume] in Serum or Plasma",
    "17861-6": "Calcium [Mass/volume] in Serum or Plasma",
    "2601-3": "Magnesium [Moles/volume] in Serum or Plasma",
    "2498-4": "Iron [Mass/volume] in Serum or Plasma",
    "2502-3": "Iron saturation [Mass Fraction] in Serum or Plasma",
    "13965-9": "Homocysteine [Moles/volume] in Serum or Plasma",
    "8480-6": "Systolic blood pressure",
    "8462-4": "Diastolic blood pressure",
    "29463-7": "Body weight",
    "39156-5": "Body mass index (BMI) [Ratio]",
    "8280-0": "Waist Circumference at umbilicus by Tape measure",
    "1754-1": "Albumin [Mass/volume] in Urine",
    "14957-5": "Microalbumin [Mass/volume] in Urine",
    "14683-7": "Creatinine [Moles/volume] in Urine",
    "9318-7": "Albumin/Creatinine [Mass Ratio] in Urine",
    "33863-2": "Cystatin C [Mass/volume] in Serum or Plasma",
}

# The molar codes of the analytes above (the codes `match(..., unit=...)` can switch to), named
# as Klarbefund's Android AnalyteDictionary.kt names them; displays only, not lab names.
UNIT_CODE_NAMES = {
    "22748-8": "Cholesterol in LDL [Moles/volume] in Serum or Plasma",
    "14646-4": "Cholesterol in HDL [Moles/volume] in Serum or Plasma",
    "70204-3": "Cholesterol non HDL [Moles/volume] in Serum or Plasma",
    "14647-2": "Cholesterol [Moles/volume] in Serum or Plasma",
    "43583-4": "Lipoprotein a [Moles/volume] in Serum or Plasma",
    "14927-8": "Triglyceride [Moles/volume] in Serum or Plasma",
    "14749-6": "Glucose [Moles/volume] in Serum or Plasma",
    "14631-6": "Bilirubin.total [Moles/volume] in Serum or Plasma",
    "14682-9": "Creatinine [Moles/volume] in Serum or Plasma",
    "22664-7": "Urea [Moles/volume] in Serum or Plasma",
    "14933-6": "Urate [Moles/volume] in Serum or Plasma",
    "68438-1": "25-Hydroxyvitamin D3+25-Hydroxyvitamin D2 [Moles/volume] in Serum or Plasma",
    "14685-2": "Cobalamin (Vitamin B12) [Moles/volume] in Serum or Plasma",
    "59260-0": "Hemoglobin [Moles/volume] in Blood",
    "2000-8": "Calcium [Moles/volume] in Serum or Plasma",
    "19123-9": "Magnesium [Mass/volume] in Serum or Plasma",
    "14798-3": "Iron [Moles/volume] in Serum or Plasma",
}

# What a LOINC long name says beyond the analyte: the property in brackets, and the
# specimen and method every blood test shares. The urine specimen stays: it tells
# "Creatinine in Urine" from serum creatinine.
_LOINC_NOISE = re.compile(r"\[[^\]]*\]|\bin (?:Serum, Plasma or Blood|Serum or Plasma|Blood|Red Blood Cells)\b"
                          r"|\bof Blood\b|\bby Automated count\b|/1\.73 sq M")


def short_loinc_name(display: str) -> str:
    return " ".join(_LOINC_NOISE.sub(" ", display).split())


GROUP_CODE = {"ldl": "2089-1"}


def _group_names() -> list[tuple[str, str, str]]:
    """(name, code, source) for the anamnesis groups, English and German, each on its group's
    first code that NAMES has; LDL on the measured mg/dL code, not the calculated one."""
    from . import anamnesis, german
    out = []
    for g in anamnesis.GROUPS:
        code = GROUP_CODE.get(g["id"]) or next((c for c in g["codes"] if c in NAMES), None)
        if code:
            out.append((g["name"], code, "anamnesis"))
            if de := german.ANAMNESIS["groups"].get(g["id"]):
                out.append((de, code, "anamnesis-de"))
    return out


def vocabulary() -> list[tuple[str, str, str]]:
    """(name, LOINC code, source) from the tables in the repo, the same for everyone."""
    rows = [(n, code, "curated") for code, names in NAMES.items() for n in names]
    rows += [(short_loinc_name(d), code, "loinc") for code, d in LOINC_NAMES.items()]
    return rows + _group_names()


STORE_NAMES = """
MATCH (o:Observation)-[:CODED_BY]->(lc:LoincCode)
WHERE o.display IS NOT NULL
RETURN DISTINCT o.display AS name, lc.code AS code
"""


def rows(conn) -> list[dict]:
    """Every name with its code and embedding: the tables, plus each coded value's printed name."""
    found = [(r["name"], r["code"], "observation") for r in conn.execute(STORE_NAMES)]
    out: dict[str, dict] = {}
    for name, code, source in vocabulary() + found:
        norm = normalize(name)
        if not norm:
            continue
        key = f"{norm}|{code}"
        if key not in out:  # the first source that brings a name keeps it
            out[key] = {"id": key, "text": name, "normalized": norm, "code": code, "source": source,
                        "embedding": embed(name)}
    return list(out.values())


SEED_DISPLAYS = """
UNWIND $displays AS d
MATCH (lc:LoincCode {code: d.code})
SET lc.display = coalesce(lc.display, d.display)
RETURN count(lc) AS displays
"""

# Names whose code the graph does not have are left out (MATCH, not MERGE): no invented codes.
SEED_NAMES = """
UNWIND $names AS n
MATCH (lc:LoincCode {code: n.code})
MERGE (ln:LabName {id: n.id})
SET ln.text = n.text, ln.normalized = n.normalized, ln.source = n.source, ln.embedding = n.embedding
MERGE (ln)-[:NAMES]->(lc)
RETURN count(ln) AS n
"""

PRUNE_NAMES = """
MATCH (ln:LabName)
WHERE NOT ln.id IN $ids OR NOT (ln)-[:NAMES]->(:LoincCode)
DETACH DELETE ln
RETURN count(*) AS prunedLabNames
"""


def seed(conn) -> dict[str, int]:
    """Writes the LabName nodes and the vector index; idempotent, and run again after an import
    brings new printed names."""
    for stmt in SCHEMA:
        conn.execute(stmt)
    names = rows(conn)
    conn.autocommit = False
    try:
        counts = dict(conn.execute(SEED_DISPLAYS, {"displays": [{"code": c, "display": d}
                                                                 for c, d in {**LOINC_NAMES, **UNIT_CODE_NAMES}.items()]}).single())
        conn.execute(SEED_NAMES, {"names": names})
        counts.update(dict(conn.execute(PRUNE_NAMES, {"ids": [n["id"] for n in names]}).single()))
        counts["labNames"] = conn.execute("MATCH (ln:LabName) RETURN count(ln) AS n").single()["n"]
        conn.commit()
        return counts
    except Exception:
        conn.rollback()
        raise
    finally:
        conn.autocommit = True


# What the graph knows about a code: its display, reference ranges, the risks it marks, and
# how many of the person's values carry it (copies counted once).
CODE_FACTS = """
MATCH (lc:LoincCode {code: $code})
OPTIONAL MATCH (rr:ReferenceRange)-[:APPLIES_TO]->(lc)
OPTIONAL MATCH (lc)-[:MARKER_OF]->(h:HealthRisk)
OPTIONAL MATCH (o:Observation)-[:CODED_BY]->(lc) WHERE o.duplicateOf IS NULL
RETURN lc.display AS display, count(DISTINCT rr) AS ranges, collect(DISTINCT h.id) AS risks,
       count(DISTINCT o) AS values
"""

# The nearest names, one row per LOINC code (its best name), with what the graph knows
# about that code: reference ranges, the risks it marks, and how many of the person's
# values carry it. Relate's score is rebounded to [0, 1]; 2 * score - 1 is the cosine.
MATCH_NAME = f"""
CALL db.index.vector.queryNodes('{INDEX}', $candidates, $embedding) YIELD node, score
MATCH (node)-[:NAMES]->(lc:LoincCode)
WITH lc, node, 2 * score - 1 AS similarity
ORDER BY similarity DESC, node.text
WITH lc, collect(node.text)[0] AS name, max(similarity) AS similarity
ORDER BY similarity DESC, lc.code
LIMIT $k
OPTIONAL MATCH (rr:ReferenceRange)-[:APPLIES_TO]->(lc)
OPTIONAL MATCH (lc)-[:MARKER_OF]->(h:HealthRisk)
OPTIONAL MATCH (o:Observation)-[:CODED_BY]->(lc) WHERE o.duplicateOf IS NULL
WITH lc, name, similarity, count(DISTINCT rr) AS ranges, collect(DISTINCT h.id) AS risks,
     count(DISTINCT o) AS values
RETURN lc.code AS loinc, lc.display AS display, name AS nearestName, similarity AS score,
       ranges, risks, values
ORDER BY score DESC, loinc
"""

# The code for the same analyte in another unit: a LoincCode whose ReferenceRange has the
# same analyteKey and that unit (mmol/L LDL is 22748-8, mg/dL LDL 2089-1).
UNIT_SIBLING = """
MATCH (:LoincCode {code: $code})<-[:APPLIES_TO]-(rr:ReferenceRange)
MATCH (other:ReferenceRange {analyteKey: rr.analyteKey})-[:APPLIES_TO]->(lc:LoincCode)
WHERE toLower(other.ucum) = toLower($unit)
RETURN DISTINCT lc.code AS code, lc.display AS display
"""


def match(conn, name: str, k: int = 5, unit: str | None = None) -> list[dict]:
    """The k LOINC codes whose known names are nearest to `name`, best first.

    `score` is the cosine of the two names' trigram vectors (1 = the same trigrams);
    `confident` is score >= CONFIDENT. With `unit`, a code whose ReferenceRange table has
    a sibling code for that unit is swapped for it (and says so in `unitCodeFor`)."""
    vec = embed(name)
    if not any(vec):
        return []
    rows = [dict(r) for r in conn.execute(MATCH_NAME, {"embedding": vec, "k": k, "candidates": max(4 * k, 20)})]
    for r in rows:
        r["score"] = round(r["score"], 3)
        r["risks"] = sorted(r["risks"])
        r["confident"] = r["score"] >= CONFIDENT
        if unit:
            sib = sorted((s["code"], s["display"])
                         for s in conn.execute(UNIT_SIBLING, {"code": r["loinc"], "unit": unit}))
            if sib and r["loinc"] not in {c for c, _ in sib}:
                r["unitCodeFor"], r["loinc"] = r["loinc"], sib[0][0]
                r.update(dict(conn.execute(CODE_FACTS, {"code": r["loinc"]}).single()))
                r["risks"] = sorted(r["risks"])
    return rows

