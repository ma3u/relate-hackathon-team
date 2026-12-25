"""The 3D view marks a value against the lab's range only where a printed "<5" or ">90" settles it.

The rule is judge() in health_graph/bounds.py; the same cases run in Swift (Graph3DRangeTests.swift) and in C#
(DomainAndGraph3DTests.cs). All values are made up."""
import json
import re
import shutil
import subprocess
import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "scripts"))
import graph3d  # noqa: E402

# value, comparator, low, high -> what the page may say: outside "below" or "above", "open", or nothing
CASES = [
    (0.3, "<", None, 0.1, "open"),    # anything below 0.3: nobody can tell
    (0.05, "<", None, 0.1, None),
    (5, "<", 5, 30, "below"),
    (5, "<", 10, 30, "below"),
    (5, "<", 3, 30, "open"),          # may be under 3
    (0.6, "<", 0, 5, None),           # a lower limit of 0 rules nothing out
    (90, ">", None, 90, "above"),
    (90, ">", None, 80, "above"),
    (90, ">", 100, None, "open"),
    (90, ">", 60, None, None),
    (90, ">", 60, 120, "open"),       # may be over 120
    (90, ">=", None, 80, "above"),
    (5, "<=", 10, None, "below"),
    (5, "<=", 5, 30, "open"),         # exactly 5 is inside
    (90, ">=", None, 90, "open"),     # exactly 90 is inside
    (5, "<", -2, 10, "open"),         # a scale below zero: may be under -2
    (0.3, None, None, 0.1, "above"),
    (0.3, "", 0.5, None, "below"),
    (0.3, None, 0.1, 0.5, None),
    (5, "<", None, None, None),
]


def node(value, comparator, low, high):
    p = {"display": "Test", "valueQuantity": value, "unit": "g/L", "comparator": comparator,
         "referenceLow": low, "referenceHigh": high, "effectiveDate": "2026-09-04"}
    return graph3d.build([{"id": 1, "label": "Observation", "p": p}], [])["nodes"][0]


@pytest.mark.parametrize("value, comparator, low, high, says", CASES)
def test_a_bound_is_only_marked_where_it_settles_the_question(value, comparator, low, high, says):
    n = node(value, comparator, low, high)
    assert n.get("out") == (1 if says in ("below", "above") else None)
    assert ("Outside the lab's range" in n["d"]) == ("out" in n)
    assert n.get("cmp") == (comparator or None)


@pytest.mark.skipif(not shutil.which("node"), reason="needs Node.js")
def test_the_page_judges_by_the_same_rule_and_says_when_nobody_can_tell():
    """The page compares again, with the guideline's range: its against() on the builder's nodes."""
    page = (ROOT / "scripts" / "graph3d.html").read_text()
    function = re.search(r"^function against\(.*?^}", page, re.S | re.M).group(0)
    nodes = [node(*c[:4]) for c in CASES]
    script = f"{function}\nconsole.log(JSON.stringify({json.dumps(nodes)}.map(o => against(o, o.rl, o.rh))))"
    out = subprocess.run(["node", "-e", script], check=True, capture_output=True, text=True).stdout
    assert json.loads(out) == [c[4] for c in CASES]


@pytest.mark.skipif(not shutil.which("node"), reason="needs Node.js")
@pytest.mark.parametrize("scores, named", [
    (None, False),  # the apps' pages: no scores computed
    ({"smoker": [{"name": "SCORE2", "value": None}], "nonsmoker": []}, False),
    ({"smoker": [], "nonsmoker": [{"name": "SCORE2", "value": 4.2}]}, True),
])
def test_the_page_names_published_scores_only_where_some_were_computed(scores, named):
    page = (ROOT / "scripts" / "graph3d.html").read_text()
    flags = "\n".join(re.findall(r"^const (?:COMPUTED|HAS_SCORES) = .*$", page, re.M))
    lines = [re.search(rf"`{start}.*?`(?= \+)", page).group(0) for start in (
        "Each is sized and coloured", "This ranks them", "Größe und Farbe kommen", "Diese Übersicht ordnet")]
    data = {} if scores is None else {"scores": scores}
    script = f"const DATA = {json.dumps(data)};\n{flags}\nconsole.log(JSON.stringify([{', '.join(lines)}]))"
    out = subprocess.run(["node", "-e", script], capture_output=True, text=True, check=True).stdout
    assert ["cores" in text for text in json.loads(out)] == [named] * 4
