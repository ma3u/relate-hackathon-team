"""A result printed as a limit, "<5" or ">90", is judged only where the limit settles the question; otherwise it
"cannot be judged", never "within range". The CASES run in Swift (BoundsTests.swift) and in C# (BoundsTests.cs),
too. All values are made up."""
import pytest

from health_graph import anamnesis, bounds, knowledge, protocols, queries, risk, scores
from test_protocols import db  # noqa: F401  (the fixtures' synthetic person)

CASES = [  # value, comparator, low, high -> side
    (5, "<", 3, 30, "open"),        # may be under 3
    (5, "<", 5, 30, "low"),
    (5, "<", 10, 30, "low"),
    (5, "<=", 5, 30, "open"),       # may be exactly 5
    (5, "≤", 5, 30, "open"),
    (5, "<=", 6, None, "low"),
    (5, "<", None, 0.5, "open"),    # may be anything below 5
    (5, "<", None, 5, "ok"),
    (5, "<=", None, 5, "ok"),
    (5, "<", 0, 6, "ok"),           # a lower limit of 0 rules nothing out
    (5, "<", 0, 3, "open"),
    (5, "<", 3, None, "open"),
    (90, ">", 60, 120, "open"),     # may be over 120
    (90, ">", None, 90, "high"),
    (90, ">", None, 60, "high"),
    (90, ">=", None, 90, "open"),   # may be exactly 90
    (90, "≥", None, 90, "open"),
    (90, ">=", None, 80, "high"),
    (90, ">", 100, None, "open"),
    (90, ">", 90, None, "ok"),
    (90, ">", 60, None, "ok"),
    (90, None, 60, 120, "ok"),
    (90, "", 60, 80, "high"),
    (5, None, 5, 30, "ok"),
    (3, None, 5, 30, "low"),
]


@pytest.mark.parametrize("value, comparator, low, high, side", CASES)
def test_a_limit_is_judged_only_where_it_settles_the_question(value, comparator, low, high, side):
    assert bounds.judge(value, comparator, low, high) == side
    flag = anamnesis._flag(value, low, high, comparator)
    assert flag == side or (side == "ok" and not comparator and flag.startswith("at_limit"))


def test_an_upper_limit_outside_the_range():
    """A target "below 3.0": 3.0 itself misses it."""
    judge = lambda v, c: bounds.judge(v, c, None, 3.0, below_high=True)
    assert [judge(3.0, c) for c in (None, "<", "<=", ">", ">=")] == ["high", "ok", "open", "high", "high"]


def test_a_light_needs_one_answer_for_every_value_the_limit_allows():
    settled = lambda v, c: bounds.settled(lambda x: scores.lpa_light(x)[0], v, c)
    assert settled(7, "<") == settled(30, "<") == scores.GREEN
    assert settled(30, "<=") is None and settled(60, "<") is None and settled(40, ">") is None
    assert settled(50, ">") == scores.RED and settled(40, None) == scores.AMBER


def test_the_lab_light_never_calls_an_open_limit_within_range():
    ranges = {"22748-8": [{"sex": "any", "ucum": "mmol/L", "guidelineLow": None, "guidelineHigh": 3.0,
                           "optimalLow": None, "optimalHigh": 1.4, "sourceLabel": "ESC/EAS 2019"}]}
    ldl = lambda v, c: risk.lab_light(ranges, ("2026-01-01", v, "", "", None, None, "r", "22748-8", c), "mmol/L", None)
    assert ldl(1.4, "<")[0] == scores.GREEN
    assert ldl(3.0, ">")[0] == scores.RED
    assert ldl(7.7, "<")[:2] == (None, bounds.CANNOT)
    light, label, _ = ldl(3.0, "<")  # surely under the target, perhaps optimal
    assert light is None and label.startswith("within the guideline range") and "cannot be judged" in label
    lab = lambda v, c: risk.lab_light({}, ("2026-01-01", v, "", "", 3.0, 30.0, "r", "9999-9", c), "mg/L", None)
    assert lab(5, "<")[:2] == (None, bounds.CANNOT)
    assert lab(3, "<")[0] == lab(30, ">")[0] == scores.RED


def add(conn, rid, code, value, unit, comparator=None, date="2026-11-01", low=None, high=None):
    conn.execute("""MATCH (p:Patient) MERGE (c:LoincCode {code: $code})
                    CREATE (p)-[:HAS_OBSERVATION]->(o:Observation {resourceId: $rid, code: $code, display: $code,
                      effectiveDate: $date, valueQuantity: $value, unit: $unit, comparator: $comparator,
                      referenceLow: $low, referenceHigh: $high})-[:CODED_BY]->(c)""",
                 {"rid": rid, "code": code, "value": float(value), "unit": unit, "comparator": comparator,
                  "date": date, "low": low, "high": high})


def test_the_anamnesis_raises_no_finding_from_an_open_limit(db):  # noqa: F811
    conn, _ = db
    add(conn, "t-ldl", "2089-1", 300, "mg/dL", "<")
    plan = anamnesis.plan(conn, today="2026-11-15")
    assert not any(v["group"] == "ldl" for f in plan["findings"] for v in f["values"])
    row = next(u for u in plan["unjudged"] if u["name"] == "LDL cholesterol")
    assert (row["comparator"], row["value"]) == ("<", 300)
    add(conn, "t-ldl2", "2089-1", 300, "mg/dL", ">", date="2026-11-02")
    plan = anamnesis.plan(conn, today="2026-11-15")
    hit = next(v for f in plan["findings"] for v in f["values"] if v["group"] == "ldl")
    assert hit["trigger"] == "high" and hit["comparator"] == ">"
    assert not any(u["name"] == "LDL cholesterol" for u in plan["unjudged"])


def test_fib4_and_the_exercise_test_leave_unusable_limits_out(db):  # noqa: F811
    conn, _ = db
    conn.execute("MATCH (p:Patient) SET p.birthYear = 1966")
    for rid, code, value, unit in [("a", "1920-8", 60, "U/L"), ("b", "1742-6", 30, "U/L"),
                                   ("c", "777-3", 150, "10*9/L")]:
        add(conn, "t-" + rid, code, value, unit, date="2026-10-01")
        add(conn, "u-" + rid, code, value, unit, "<" if rid == "b" else None)
    got = conn.execute(anamnesis.FIB4).single()
    assert got["date"] == "2026-10-01"
    add(conn, "t-x", "87739-9", 250, "mm[Hg]", "<")
    assert conn.execute(anamnesis.EXERCISE_BP).fetchone() is None
    add(conn, "t-y", "87739-9", 220, "mm[Hg]", ">", date="2026-10-20")
    got = conn.execute(anamnesis.EXERCISE_BP).single()
    assert (got["value"], got["comparator"]) == (220, ">")


def test_the_nutrient_list_says_when_nobody_can_tell(db):  # noqa: F811
    conn, _ = db
    add(conn, "t-b12", "2132-9", 150, "pg/mL", "<", low=100, high=900)
    add(conn, "t-fol", "2284-8", 20, "ng/mL", ">", low=4, high=20)
    labs = protocols.nutrient_labs(conn)
    by_id = {v["id"]: v for v in labs["values"]}
    assert by_id["b12"]["status"] == bounds.CANNOT and by_id["b12"]["comparator"] == "<"
    assert by_id["folate"]["status"] == "above the lab's range"
    assert any("<150 pg/mL" in n and "cannot be judged" in n for n in labs["notes"])


def test_a_limit_fills_in_no_answer(db):  # noqa: F811
    conn, _ = db
    conn.execute("MATCH (o:Observation)-[:CODED_BY]->(c:LoincCode) "
                 "WHERE c.code IN ['4548-4', '17856-6', '1558-6', '2345-7'] DETACH DELETE o")
    add(conn, "t-glu", "2345-7", 140, "mg/dL", "<")
    assert not {"glucose", "glucose_ever_high"} & protocols.facts(conn, "2026-11-15").keys()
    add(conn, "t-glu2", "2345-7", 200, "mg/dL", ">", date="2026-10-01")
    fact = protocols.facts(conn, "2026-11-15")["glucose_ever_high"]
    assert fact["value"] is True and ">200" in fact["text"]


def test_scores_name_the_limit_they_left_out(db):  # noqa: F811
    conn, _ = db
    conn.execute("MATCH (o:Observation) DETACH DELETE o")
    by_name = lambda: {s.name.split(" (")[0]: s for s in risk.compute_scores(conn, 55, "male", False, "moderate")}
    add(conn, "cr", "2160-0", 0.5, "mg/dL", "<")
    add(conn, "tc", "2093-3", 300, "mg/dL", "<")
    add(conn, "hdl", "2085-9", 50, "mg/dL")
    add(conn, "sbp", "8480-6", 130, "mm[Hg]")
    add(conn, "tg", "2571-8", 40, "mg/dL", "<")
    got = by_name()
    for name, limit in [("eGFR", "creatinine <0.5 mg/dL"), ("SCORE2", "total cholesterol <7.7"),
                        ("Non-HDL cholesterol", "total cholesterol <7.7"),
                        ("Triglyceride/HDL ratio", "triglycerides <0.45"), ("TyG index", "triglycerides <0.45")]:
        assert got[name].value is None and got[name].light is None and limit in got[name].note, name
    add(conn, "cr0", "2160-0", 1.0, "mg/dL", date="2026-09-01")  # an exact one before it: used, and the limit named
    egfr = by_name()["eGFR"]
    assert egfr.value and egfr.observations == ["cr0"] and "creatinine <0.5 mg/dL (2026-11-01)" in egfr.note


def test_a_value_with_cut_offs_keeps_its_light_where_the_limit_settles_it(db):  # noqa: F811
    conn, _ = db
    conn.execute("MATCH (o:Observation) DETACH DELETE o")
    add(conn, "lpa", "10835-7", 7, "mg/dL", "<")
    add(conn, "ldl", "13457-7", 300, "mg/dL", "<")
    add(conn, "alb", "14957-5", 3, "mg/L", "<")
    add(conn, "ucr", "14683-7", 5, "mmol/L")
    got = {s.name: s for s in risk.compute_scores(conn, 55, "male", False, "moderate")}
    assert got["Lp(a)"].light == scores.GREEN and got["Lp(a)"].comparator == "<"
    assert got["LDL cholesterol"].light is None and got["LDL cholesterol"].band == bounds.CANNOT
    uacr = got["Urine albumin/creatinine ratio"]
    assert uacr.light == scores.GREEN and uacr.comparator == "<" and uacr.value == pytest.approx(0.6)


def test_a_stored_score_from_a_limit_is_not_used_and_goes(db):  # noqa: F811
    """Earlier versions took "<30" for 30 and stored the result; now nothing would replace it."""
    conn, _ = db
    knowledge.seed(conn)
    conn.execute("MATCH (o:Observation) DETACH DELETE o")
    patient = conn.execute("MATCH (p:Patient) RETURN p.id AS id").single()["id"]
    add(conn, "ast", "1920-8", 60, "U/L")
    add(conn, "alt", "1742-6", 30, "U/L", "<")
    add(conn, "plt", "777-3", 150, "10*9/L")
    add(conn, "cr", "2160-0", 1.0, "mg/dL")
    store = lambda score, value, inputs: knowledge.store_score(
        conn, patient, score, value, "band", "amber", inputs, "age 60", None, "2026-11-02T00:00:00+00:00")
    fib4 = lambda: [f for f in anamnesis.plan(conn, today="2026-11-15")["findings"] if f["id"] == "fib4"]

    store("egfr", 80.0, ["cr"])
    store("fib4", 4.4, ["ast", "plt"])
    assert fib4()  # from exact values: still used
    store("fib4", 4.4, ["ast", "alt", "plt"])
    assert not fib4()
    rows = [dict(r) for r in conn.execute(queries.QUERIES["scores"][1])]
    assert any("alt" not in i and " <30" in i for r in rows for i in r["inputs"])

    assert knowledge.drop_scores_from_limits(conn, patient) == ["fib4"]
    assert knowledge.drop_scores_from_limits(conn, patient) == []
    left = [r["id"] for r in conn.execute("MATCH (:Patient)-[:HAS_SCORE]->(:ScoreResult)-[:OF]->(s) RETURN s.id AS id")]
    assert left == ["egfr"]
    assert conn.execute("MATCH (o:Observation) RETURN count(o) AS n").single()["n"] == 4  # the values stay
