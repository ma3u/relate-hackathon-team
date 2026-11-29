"""Numbers in a paper that must fit each other (health_graph/integrity.py, issue #34)."""
import pytest

from health_graph import __main__ as cli, evidence, integrity as I


def test_p_from_a_ratio_and_its_interval():
    # CLEAR Outcomes, NEJM 2023: HR 0.87 (0.79 to 0.96), reported p = 0.004
    assert I.p_from_ci(0.87, 0.79, 0.96) == pytest.approx(0.005, abs=0.001)
    assert I.p_fits(0.004, 0.87, 0.79, 0.96) == []
    # Altman & Bland's worked example: a difference of 1.25 (0.15 to 2.35) gives p = 0.026
    assert I.p_from_ci(1.25, 0.15, 2.35, ratio=False) == pytest.approx(0.026, abs=0.001)


def test_a_p_on_the_other_side_of_005_is_found():
    why = I.p_fits(0.21, 0.87, 0.79, 0.96)
    assert why and "different sides of 0.05" in why[0]
    # a factor of three off, same side
    assert I.p_fits(0.04, 1.02, 0.90, 1.15)[0].startswith("reported p = 0.04")


def test_an_estimate_outside_the_middle_of_its_interval():
    assert I.ci_centred(0.87, 0.79, 0.96)
    assert not I.ci_centred(0.95, 0.79, 0.96)
    assert "not in the middle" in I.p_fits(0.004, 0.95, 0.79, 0.96)[-1]


def test_format_p():
    assert [I.format_p(p) for p in (0.0004, 0.0051, 0.7512)] == ["p < 0.001", "p = 0.005", "p = 0.75"]


def test_grim():
    assert not I.grim(3.47, 21, 2)          # 72/21 = 3.43, 73/21 = 3.48
    assert I.grim(3.48, 21, 2)
    assert I.grim(3.47, 21, 2, items=5)     # 364/105 = 3.4667
    with pytest.raises(ValueError):
        I.grim(1.0, 0, 2)


def test_dispersion():
    assert I.dispersion(5.0, 2.0) == []
    assert I.dispersion(12, 30, 40)[0].startswith("skewed")
    assert I.dispersion(1, 5, 9)[0].startswith("impossible")   # max SD is 1 * sqrt(9) = 3


def test_percent():
    assert I.percent_fits(17, 60, 28.3)
    assert not I.percent_fits(17, 60, 26.7)
    assert I.percent_fits(1, 8, 12.5) and I.percent_fits(1, 8, 13, decimals=0) and I.percent_fits(1, 8, 12, decimals=0)


def test_the_cli_says_look_closer_and_exits_one(capsys):
    assert cli.main(["check", "--ci", "0.87", "0.79", "0.96", "--p", "0.004"]) == 0
    assert "p = 0.005 from the interval" in capsys.readouterr().out
    assert cli.main(["check", "--mean", "3.47", "--n", "21", "--decimals", "2"]) == 1
    assert "LOOK CLOSER: GRIM" in capsys.readouterr().out


def test_every_appraised_study_has_a_kind_and_trials_their_registry():
    kinds = [evidence.study_type(s) for s in evidence.STUDY_KIND]
    assert all(k["studyType"] and k["studyTypeDe"] for k in kinds)
    assert set(evidence.STUDY_KIND) == set(evidence.GATE_FACTS)
    horizon = evidence.study_type("lpa-horizon-2026")
    assert horizon["studyTypeDe"] == "klinische Prüfung eines Arzneimittels, Phase III, randomisiert, doppelblind"
    assert (horizon["phase"], horizon["clinicalTrial"], horizon["registeredAfterStart"]) == ("III", True, False)
    # a strategy trial has no drug phase; it was registered nine months after it started
    tst = evidence.study_type("tst-2020")
    assert tst["phase"] is None and "ohne Arzneimittel-Phase" in tst["studyTypeDe"] and tst["registeredAfterStart"]
    # in a trial registry, but observational: not what a treatment does
    keto = evidence.study_type("keto-cta-2025")
    assert keto["clinicalTrial"] is False and keto["registeredAfterStart"] is True
    assert "keine Interventionsstudie" in keto["studyTypeDe"]
    # the registry dates agree with the gate's "registered in advance"
    for sid, reg in evidence.REGISTRY.items():
        if evidence.KINDS[evidence.STUDY_KIND[sid]][2]:
            assert evidence.GATE_FACTS[sid][2] == (not evidence.study_type(sid)["registeredAfterStart"]), sid
