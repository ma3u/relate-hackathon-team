"""Derive two more SYNTHETIC lab reports from the Klarbefund golden fixture.

All people, labs and values are fictional. The golden bundle comes from
ma3u/MinimumViableHealthDataspacev2 (services/epa-ingest); its copy here is
apps/ios/Tests/SharedTests/Fixtures/fhir-golden-bundle.json. The two derived reports give the demo a time series.
Each derived value's source line (the line on the paper) prints its own value.

It also writes fixtures/sample/2026-09-04-praxis-muster.json, used only for the
sample graph (scripts/build_sample.py): the golden report plus the values a
full check-up at that practice would print (lipid panel, fasting glucose,
creatinine, liver enzymes, platelets, urine albumin and creatinine, blood
pressure), and the person's year of birth and sex as Klarbefund sends them
when its opt-in switch is on. With them `python -m health_graph scores` can
compute and store every risk score. The tests read fixtures/fhir/, which keeps
the golden report as it was.

Run from the repo root:  python3 fixtures/make_synthetic.py
"""
import copy
import json
from pathlib import Path

HERE = Path(__file__).parent / "fhir"
SAMPLE = Path(__file__).parent / "sample"
GOLDEN = HERE / "2026-09-04-praxis-muster.json"
SOURCE_KIND = "https://ehds.mabu.red/fhir/StructureDefinition/epa-ingest-source-kind"
SOURCE_LINE = "https://ehds.mabu.red/fhir/StructureDefinition/epa-ingest-source-line"
OCR_CONF = "https://ehds.mabu.red/fhir/StructureDefinition/epa-ingest-ocr-confidence"
VERIFIED = "https://ehds.mabu.red/fhir/StructureDefinition/epa-ingest-verified-by-patient"
ORIGINAL = "https://ehds.mabu.red/fhir/StructureDefinition/epa-ingest-original-reading"
UCUM = "http://unitsofmeasure.org"

# report id, date, lab, source kind, {LOINC: new value}
REPORTS = [
    ("rpt-2026-03-12", "2026-03-12", "Labor Beispielstadt", "lab-issued-digital",
     {"2089-1": 162, "4548-4": 5.9, "33762-6": 410, "2276-4": 22, "1988-5": 1.1, "29463-7": 84}),
    ("rpt-2026-06-10", "2026-06-10", "Praxis Dr. Muster", "ocr-transcribed",
     {"2089-1": 150, "4548-4": 5.6, "33762-6": 780, "2276-4": 15, "1988-5": 4.2, "29463-7": 82}),
]

# The check-up values of the sample's 2026-09-04 report: LOINC, printed name, value, UCUM unit,
# unit as printed, printed range, (low, high) of that range, category. Fictional, plausible for
# a man in his fifties: lipids a little high, the rest within the lab's ranges.
CHECKUP = [
    ("2093-3", "Cholesterin gesamt", 231, "mg/dL", "mg/dl", "< 200", (None, 200), "laboratory"),
    ("2085-9", "HDL-Cholesterin", 48, "mg/dL", "mg/dl", "> 40", (40, None), "laboratory"),
    ("2571-8", "Triglyceride", 168, "mg/dL", "mg/dl", "< 150", (None, 150), "laboratory"),
    ("1558-6", "Glucose nüchtern", 104, "mg/dL", "mg/dl", "70 - 100", (70, 100), "laboratory"),
    ("2160-0", "Kreatinin", 1.04, "mg/dL", "mg/dl", "0,70 - 1,20", (0.7, 1.2), "laboratory"),
    ("1920-8", "GOT (ASAT)", 29, "U/L", "U/l", "< 50", (None, 50), "laboratory"),
    ("1742-6", "GPT (ALAT)", 41, "U/L", "U/l", "< 50", (None, 50), "laboratory"),
    ("777-3", "Thrombozyten", 238, "10*3/uL", "Tsd/µl", "150 - 400", (150, 400), "laboratory"),
    ("1754-1", "Albumin im Urin", 18, "mg/L", "mg/l", "< 20", (None, 20), "laboratory"),
    ("14683-7", "Kreatinin im Urin", 9.8, "mmol/L", "mmol/l", "", (None, None), "laboratory"),
    ("8480-6", "Blutdruck systolisch", 136, "mm[Hg]", "mmHg", "", (None, None), "vital-signs"),
    ("8462-4", "Blutdruck diastolisch", 84, "mm[Hg]", "mmHg", "", (None, None), "vital-signs"),
]
SAMPLE_PATIENT = {"birthDate": "1972", "gender": "male"}  # the year only, as Klarbefund sends it


def printed(value, comparator=None) -> str:
    """A value as a German lab prints it: decimal comma, a dot between thousands (1.240)."""
    if isinstance(value, int):
        text = f"{value:,}".replace(",", ".")
    else:
        text = f"{value:g}".replace(".", ",")
    return (comparator or "") + text


def with_value(line: str, value, comparator=None) -> str:
    """The source line with its value column (the second, columns are two spaces apart) printed anew."""
    cols = line.split("  ")
    if len(cols) > 1:
        cols[1] = printed(value, comparator)
    return "  ".join(cols)


def loinc_of(obs):
    for c in obs.get("code", {}).get("coding", []):
        if c.get("system") == "http://loinc.org":
            return c["code"]
    return None


def derive(golden, report_id, date, lab, kind, values):
    b = copy.deepcopy(golden)
    b["identifier"] = {"system": "urn:klarbefund:report", "value": report_id}
    doc_title = f"laborbefund-{date}.pdf"
    status = "final" if kind == "lab-issued-digital" else "preliminary"
    for e in b["entry"]:
        r = e["resource"]
        t = r["resourceType"]
        if t == "DocumentReference":
            r["description"] = doc_title
            r["content"][0]["attachment"] = {"title": doc_title, "creation": date}
        elif t == "DiagnosticReport":
            r["effectiveDateTime"] = date
            r["status"] = status
            r["performer"] = [{"display": lab}]
            r["presentedForm"] = [{"title": doc_title}]
        elif t == "Provenance":
            if kind == "lab-issued-digital":
                r["activity"]["text"] = "Values read from the lab's digital report"
                r["agent"][0]["who"]["display"] = "klarbefund (digital import)"
        elif t == "Observation":
            r["effectiveDateTime"] = date
            r["status"] = status
            exts = []
            for x in r.get("extension", []):
                if x["url"] == SOURCE_KIND:
                    x = {"url": SOURCE_KIND, "valueCode": kind}
                if x["url"] in (OCR_CONF, VERIFIED, ORIGINAL) and kind == "lab-issued-digital":
                    continue  # no OCR artefacts on a digital report
                exts.append(x)
            r["extension"] = exts
            code = loinc_of(r)
            if code in values and "valueQuantity" in r:
                r["valueQuantity"]["value"] = values[code]
                r["valueQuantity"].pop("comparator", None)
                for x in exts:  # the line on the paper shows this report's value
                    if x["url"] == SOURCE_LINE:
                        x["valueString"] = with_value(x["valueString"], values[code])
    return b


def checkup(golden):
    """The golden report with the check-up values, and the person's year of birth and sex."""
    b = copy.deepcopy(golden)
    entries = b["entry"]
    for e in entries:
        if e["resource"]["resourceType"] == "Patient":
            e["resource"].update(SAMPLE_PATIENT)
    report = next(e["resource"] for e in entries if e["resource"]["resourceType"] == "DiagnosticReport")
    provenance = next(e["resource"] for e in entries if e["resource"]["resourceType"] == "Provenance")
    n = sum(e["resource"]["resourceType"] == "Observation" for e in entries)
    for i, (code, name, value, unit, unit_printed, range_text, (low, high), category) in enumerate(CHECKUP):
        oid = f"obs-{n + i + 1}"
        obs = {
            "resourceType": "Observation", "id": oid, "status": report["status"],
            "extension": [
                {"url": SOURCE_KIND, "valueCode": "ocr-transcribed"},
                {"url": SOURCE_LINE, "valueString": "  ".join(filter(None, [name, printed(value), unit_printed,
                                                                             range_text]))},
            ],
            "category": [{"coding": [{"system": "http://terminology.hl7.org/CodeSystem/observation-category",
                                      "code": category}]}],
            "code": {"coding": [{"system": "http://loinc.org", "code": code}], "text": name},
            "subject": {"reference": "Patient/example-patient"},
            "effectiveDateTime": report["effectiveDateTime"],
            "valueQuantity": {"value": value, "unit": unit, "system": UCUM, "code": unit},
        }
        if range_text:
            rng = {"text": range_text}
            if low is not None:
                rng["low"] = {"value": low, "unit": unit, "system": UCUM, "code": unit}
            if high is not None:
                rng["high"] = {"value": high, "unit": unit, "system": UCUM, "code": unit}
            obs["referenceRange"] = [rng]
        entries.append({"fullUrl": f"urn:uuid:Observation-{oid}", "resource": obs})
        report["result"].append({"reference": f"Observation/{oid}"})
        provenance["target"].append({"reference": f"Observation/{oid}"})
    return b


def main():
    golden = json.loads(GOLDEN.read_text(encoding="utf-8"))
    for report_id, date, lab, kind, values in REPORTS:
        slug = lab.lower().replace("dr. ", "").replace(" ", "-")
        out = HERE / f"{date}-{slug}.json"
        out.write_text(json.dumps(derive(golden, report_id, date, lab, kind, values),
                                  ensure_ascii=False, indent=2), encoding="utf-8")
        print("wrote", out)
    SAMPLE.mkdir(exist_ok=True)
    out = SAMPLE / GOLDEN.name
    out.write_text(json.dumps(checkup(golden), ensure_ascii=False, indent=2), encoding="utf-8")
    print("wrote", out)


if __name__ == "__main__":
    main()
