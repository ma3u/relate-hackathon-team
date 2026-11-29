"""The graph's trial facts against ClinicalTrials.gov (health_graph/registry.py, issue #34). No network:
a fake registry answers in the API v2 shape."""
import pytest

from health_graph import __main__ as cli, evidence, registry


def record(kept: tuple) -> dict:
    """What ClinicalTrials.gov API v2 returns for the fields the check asks for."""
    nct, kind, phase, allocation, masking, submitted, start = kept
    design = {"studyType": kind}
    if phase:
        design["phases"] = phase.split("/")
    info = {}
    if allocation:
        info["allocation"] = allocation
    if masking:
        info["maskingInfo"] = {"masking": masking}
    if info:
        design["designInfo"] = info
    return {"protocolSection": {"designModule": design, "statusModule": {
        "studyFirstSubmitDate": submitted, "startDateStruct": {"date": start}}}}


def same_as_graph(nct: str) -> dict:
    return record(next(v for v in evidence.REGISTRY.values() if v[0] == nct))


def test_facts_reads_the_api_shape():
    kept = evidence.REGISTRY["lpa-horizon-2026"]
    assert registry.facts(record(kept), kept[0]) == kept
    keto = evidence.REGISTRY["keto-cta-2025"]   # observational: no phase, allocation or masking
    assert registry.facts(record(keto), keto[0]) == keto


def test_all_agree():
    rows = registry.check(fetch=same_as_graph)
    assert len(rows) == len(evidence.REGISTRY) and all(r["differences"] == [] for r in rows)
    text, code = registry.report(rows)
    assert code == 0 and text.count("same ") == len(evidence.REGISTRY)


def test_a_changed_phase_and_date_are_named():
    def fetch(nct):
        r = same_as_graph(nct)
        if nct == "NCT04023552":
            r["protocolSection"]["designModule"]["phases"] = ["PHASE2", "PHASE3"]
            r["protocolSection"]["statusModule"]["studyFirstSubmitDate"] = "2020-01-01"
        return r
    rows = {r["study"]: r for r in registry.check(fetch=fetch)}
    why = rows["lpa-horizon-2026"]["differences"]
    assert "phase: graph 'PHASE3', registry 'PHASE2/PHASE3'" in why
    assert any(w.startswith("first submitted") for w in why)
    text, code = registry.report(list(rows.values()))
    assert code == 1 and "DIFFERENT  lpa-horizon-2026" in text


def test_an_unreachable_registry_is_not_a_pass():
    def fetch(nct):
        raise OSError("certificate verify failed")
    text, code = registry.report(registry.check(fetch=fetch))
    assert code == 2 and "NOT READ" in text and "same" not in text.split("\n")[0]


def test_the_cli(monkeypatch, capsys):
    monkeypatch.setattr(registry, "_fetch", same_as_graph)
    assert cli.main(["registry"]) == 0
    assert "Checked against ClinicalTrials.gov" in capsys.readouterr().out


@pytest.mark.parametrize("st_id", sorted(evidence.REGISTRY))
def test_every_registered_study_has_a_kind(st_id):
    assert st_id in evidence.STUDY_KIND
