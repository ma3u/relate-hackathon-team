#!/usr/bin/env python3
"""Builds docs/try/sample-graph.json, the graph behind klarbefund.mabu.red/try/.

That page runs Relate in the browser (WebAssembly, docs/try/vendor/). The
WASM build cannot open a .rl file, so this script reads the synthetic sample
graph (examples/health-graph/health.rl, no real person) and writes every node
(labels and properties) and every relationship (type and properties) as
compact JSON, with the schema statements of health_graph/schema.cypher. The
page creates the schema and loads the data with batched UNWIND ... CREATE.

The sample is copied to a temporary folder first and opened read-only there,
so the file in the repository is never touched.

    uv run python scripts/build_try_demo.py
"""

import json
import shutil
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))

import relate  # noqa: E402

from health_graph import labnames, store  # noqa: E402

SAMPLE = ROOT / "examples" / "health-graph" / "health.rl"
OUT = ROOT / "docs" / "try" / "sample-graph.json"


def _whole_floats(props: dict) -> list[str]:
    """Keys whose value is a float with nothing after the point (43.0).

    JSON in the browser turns 43.0 into 43, an integer; the page sets these
    back to floats after loading so toString() and types match the store."""
    return sorted(k for k, v in props.items() if isinstance(v, float) and v.is_integer())


def export(db: Path) -> dict:
    conn = relate.connect(str(db), read_only=True)
    nodes, rels, floats = [], [], {"nodes": [], "rels": []}
    ids = {}
    for r in conn.execute("MATCH (n) RETURN elementId(n) AS id, labels(n) AS labels, properties(n) AS props "
                          "ORDER BY id(n)"):
        i = ids[r["id"]] = len(ids)
        nodes.append([i, sorted(r["labels"]), r["props"]])
        floats["nodes"] += [[i, k] for k in _whole_floats(r["props"])]
    for r in conn.execute("MATCH (a)-[r]->(b) RETURN elementId(a) AS a, elementId(b) AS b, type(r) AS type, "
                          "properties(r) AS props ORDER BY id(r)"):
        s, t = ids[r["a"]], ids[r["b"]]
        rels.append([s, t, r["type"], r["props"]])
        floats["rels"] += [[s, t, r["type"], k] for k in _whole_floats(r["props"])]
    conn.close()
    return {
        "source": "examples/health-graph/health.rl (synthetic, no real person)",
        "schema": store.statements(ROOT / "health_graph" / "schema.cypher") + list(labnames.SCHEMA),
        "nodeCount": len(nodes),
        "relationshipCount": len(rels),
        # node: [id, labels, properties]; relationship: [start id, end id, type, properties]
        "nodes": nodes,
        "relationships": rels,
        "floats": floats,
    }


def main() -> int:
    with tempfile.TemporaryDirectory() as tmp:
        db = Path(tmp) / "sample.rl"
        shutil.copy(SAMPLE, db)
        data = export(db)
    OUT.parent.mkdir(parents=True, exist_ok=True)
    OUT.write_text(json.dumps(data, ensure_ascii=False, separators=(",", ":")) + "\n", encoding="utf-8")
    print(f"{OUT.relative_to(ROOT)}: {data['nodeCount']} nodes, {data['relationshipCount']} relationships, "
          f"{OUT.stat().st_size // 1024} KB")
    return 0


if __name__ == "__main__":
    sys.exit(main())
