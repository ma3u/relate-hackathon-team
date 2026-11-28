"""'Also mich': which clinical questions concern the person (guidelines.QUESTIONS_FOR_ME).

A fictional person only: born 1968, takes a statin, Lp(a) never measured. Then the same person with an
Lp(a) value, without a birth year, and at 80.
"""
import pytest

from health_graph import evidence, guidelines as G, knowledge, store

YEAR = 2026


@pytest.fixture()
def db(tmp_path):
    conn = store.connect(tmp_path / "health.rl")
    store.init_schema(conn)
    knowledge.seed(conn)
    conn.execute("MERGE (p:Patient {id: 'fictional'}) SET p.birthYear = 1968")
    yield conn
    conn.close()


def answer(conn, codes, authored="2026-10-01T10:00:00Z", key="a1"):
    conn.execute(
        "MATCH (p:Patient {id: 'fictional'}) "
        "MERGE (r:QuestionnaireResponse {id: $key}) SET r.authored = $authored MERGE (p)-[:HAS_RESPONSE]->(r) "
        "MERGE (a:Answer {id: $key + '|lipid-medication'}) "
        "SET a.linkId = 'lipid-medication', a.codes = $codes, a.labels = $codes, a.authored = $authored "
        "MERGE (r)-[:HAS_ANSWER]->(a)", {"key": key, "codes": codes, "authored": authored})


def lpa(conn, date="2025-04-02", duplicate=None):
    conn.execute(
        "MATCH (p:Patient {id: 'fictional'}), (c:LoincCode {code: '10835-7'}) "
        "CREATE (o:Observation {id: 'lpa-' + $date, effectiveDate: $date, valueQuantity: 1.0, unit: 'mg/dL'}) "
        "SET o.duplicateOf = $dup MERGE (p)-[:HAS_OBSERVATION]->(o) MERGE (o)-[:CODED_BY]->(c)",
        {"date": date, "dup": duplicate})


def status(conn, year=YEAR):
    return {r["question"]: r["status"] for r in G.questions_for_me(conn, year)}


def test_every_question_is_checked_once(db):
    rows = G.questions_for_me(db, YEAR)
    assert [r["question"] for r in rows] == sorted(q["id"] for q in evidence.QUESTIONS)


def test_unanswered_medication_leaves_those_questions_open(db):
    assert status(db) == {"q-ldl-target": "unknown", "q-lpa-measurement": "yes", "q-statin-muscle": "unknown",
                          "q-statin-over-75": "no", "q-statin-primary": "yes"}


def test_a_statin_brings_the_target_and_muscle_questions(db):
    answer(db, ["statin"])
    s = status(db)
    assert (s["q-ldl-target"], s["q-statin-muscle"]) == ("yes", "yes")
    rows = {r["question"]: r for r in G.questions_for_me(db, YEAR)}
    assert rows["q-ldl-target"]["age"] == 58 and rows["q-ldl-target"]["answer"] == ["statin"]
    assert "not asked" in rows["q-statin-muscle"]["note"]  # the graph never knows the symptom


def test_the_newest_answer_counts(db):
    answer(db, ["statin"], "2026-01-01T10:00:00Z", "old")
    answer(db, ["none"], "2026-10-01T10:00:00Z", "new")
    assert status(db)["q-ldl-target"] == "no"


def test_a_stopped_statin_keeps_the_muscle_question_only(db):
    answer(db, ["stopped"])
    s = status(db)
    assert (s["q-ldl-target"], s["q-statin-muscle"]) == ("no", "yes")


def test_lpa_once_measured_is_measured(db):
    lpa(db, duplicate="lpa-x")  # a duplicate does not count
    assert status(db)["q-lpa-measurement"] == "yes"
    lpa(db, "2025-04-03")
    row = next(r for r in G.questions_for_me(db, YEAR) if r["question"] == "q-lpa-measurement")
    assert (row["status"], row["measured"]) == ("measured", "2025-04-03")


def test_age_bands(db):
    assert status(db, 1968 + 39)["q-statin-primary"] == "no"
    assert status(db, 1968 + 75)["q-statin-primary"] == "yes"
    s = status(db, 1968 + 80)
    assert (s["q-statin-primary"], s["q-statin-over-75"]) == ("no", "yes")


def test_no_birth_year_is_unknown_not_no(db):
    db.execute("MATCH (p:Patient {id: 'fictional'}) REMOVE p.birthYear")
    s = status(db)
    assert (s["q-statin-primary"], s["q-statin-over-75"], s["q-lpa-measurement"]) == ("unknown",) * 3


def test_others_shown_follows_the_reasons(db):
    rows = {r["question"]: r for r in G.questions_for_me(db, YEAR)}
    assert rows["q-statin-over-75"]["othersShown"] is False and rows["q-ldl-target"]["othersShown"] is True
