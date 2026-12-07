#!/usr/bin/env python3
"""Rebuilds examples/health-graph/health.rl, the synthetic sample graph, from the fixtures.

    .venv/bin/python scripts/build_sample.py            # write the sample
    .venv/bin/python scripts/build_sample.py --out x.rl # somewhere else

The same steps as the command line, in one place:

1. `import` the three synthetic reports (fixtures/fhir/*.json), then
   fixtures/sample/2026-09-04-praxis-muster.json, which replaces the 2026-09-04
   report with the same report plus a check-up's values (lipids, fasting glucose,
   creatinine, liver enzymes, platelets, urine albumin and creatinine, blood
   pressure) and the person's year of birth and sex (fixtures/make_synthetic.py);
2. the 16 Apple Health weekly means (fixtures/apple-health-weekly.json), as
   Klarbefund sends them;
3. `knowledge`: the knowledge layer and the lab names with their vector index;
4. `scores`: every risk score, stored with the exact values it used
   (smoking: no anamnesis answer, so assumed no; age from the year of birth,
   so the stored values move with the calendar year).

No real person: every value is synthetic. Never point this at ~/RelateHealth.
"""
import argparse
import json
import shutil
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from health_graph import __main__ as cli, fhir, store  # noqa: E402

OUT = ROOT / "examples" / "health-graph" / "health.rl"
REPORTS = sorted((ROOT / "fixtures" / "fhir").glob("*.json")) + sorted((ROOT / "fixtures" / "sample").glob("*.json"))
WEARABLES = ROOT / "fixtures" / "apple-health-weekly.json"


def build(out: Path) -> None:
    if out.exists():
        shutil.rmtree(out) if out.is_dir() else out.unlink()
    for extra in out.parent.glob(out.name + "-*"):  # a store's side files (wal, lock)
        shutil.rmtree(extra) if extra.is_dir() else extra.unlink()
    out.parent.mkdir(parents=True, exist_ok=True)
    cli.main(["import", "--db", str(out), *map(str, REPORTS)])
    conn = store.connect(out)
    patient = store.single_patient(conn)
    rows, skipped = fhir.parse_wearables(json.loads(WEARABLES.read_text(encoding="utf-8")), patient)
    print(f"{WEARABLES.relative_to(ROOT)}: {store.import_wearables(conn, patient, rows)} weekly means"
          + (f", {len(skipped)} skipped" if skipped else ""))
    print("OMOP:", ", ".join(f"{k}={v}" for k, v in store.omop_transform(conn).items()))
    conn.close()
    cli.main(["knowledge", "--db", str(out)])
    cli.main(["scores", "--db", str(out)])


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--out", type=Path, default=OUT)
    args = ap.parse_args()
    if "RelateHealth" in str(args.out.resolve()):
        sys.exit("the sample is synthetic; it never goes into the health vault")
    build(args.out)
    conn = store.connect(args.out, read_only=True)
    nodes = conn.execute("MATCH (n) RETURN count(n) AS n").single()["n"]
    rels = conn.execute("MATCH ()-[r]->() RETURN count(r) AS n").single()["n"]
    conn.close()
    print(f"{args.out}: {nodes} nodes, {rels} relationships")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
