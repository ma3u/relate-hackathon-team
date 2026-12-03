"""Writes apps/windows/HealthGraph/Generated/*.g.cs from the Python sources.

The Cypher the Windows HealthGraph library runs is the Python reference's, verbatim:
schema.cypher, omop.cypher, the statements in store.py and the named queries in
queries.py, plus knowledge, anamnesis, protocol, assessment, guideline and letter
constants.

    python scripts/gen_csharp_cypher.py            # write generated C# files
    python scripts/gen_csharp_cypher.py --check    # exit 1 when any file is stale
"""
from __future__ import annotations

import json
import re
import sys
import textwrap
import types
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

try:
    import relate  # noqa: F401
except ImportError:
    sys.modules["relate"] = types.ModuleType("relate")

from health_graph import anamnesis, assessment, german, guidelines, knowledge, letter, protocols, store  # noqa: E402
from health_graph.queries import QUERIES  # noqa: E402

GEN_DIR = ROOT / "apps/windows/HealthGraph/Generated"
CYPHER_OUT = GEN_DIR / "Cypher.g.cs"
KNOWLEDGE_OUT = GEN_DIR / "KnowledgeData.g.cs"
ANAMNESIS_OUT = GEN_DIR / "AnamnesisData.g.cs"
PROTOCOLS_OUT = GEN_DIR / "ProtocolData.g.cs"

KNOWLEDGE = [
    ("SeedRisks", "SEED_RISKS"),
    ("SeedScores", "SEED_SCORES"),
    ("SeedMarkers", "SEED_MARKERS"),
    ("SeedPruneRanges", "SEED_PRUNE_RANGES"),
    ("SeedRanges", "SEED_RANGES"),
    ("SeedRangeSources", "SEED_RANGE_SOURCES"),
    ("SeedStudies", "SEED_STUDIES"),
    ("SeedStudyCitations", "SEED_STUDY_CITATIONS"),
    ("SeedStudyMarkers", "SEED_STUDY_MARKERS"),
    ("SeedStudyScores", "SEED_STUDY_SCORES"),
    ("SeedRiskLinks", "SEED_RISK_LINKS"),
    ("SeedStudyRisks", "SEED_STUDY_RISKS"),
    ("SeedStudyAfterCutoff", "SEED_STUDY_AFTER_CUTOFF"),
    ("SeedStudyDisagrees", "SEED_STUDY_DISAGREES"),
    ("SeedQuestions", "SEED_QUESTIONS"),
    ("SeedStudyQuestions", "SEED_STUDY_QUESTIONS"),
    ("SeedVersion", "SEED_VERSION"),
]

ANAMNESIS = [
    ("AnamnesisFindings", "FINDINGS"),
    ("AnamnesisFacts", "FACTS"),
    ("AnamnesisAnswered", "ANSWERED"),
    ("AnamnesisFib4", "FIB4"),
    ("AnamnesisStoredFib4", "STORED_FIB4"),
    ("AnamnesisExerciseBp", "EXERCISE_BP"),
    ("AnamnesisSpo2", "SPO2"),
    ("AnamnesisSeed", "SEED_QUESTIONNAIRE"),
    ("AnamnesisStoreResponse", "STORE_RESPONSE"),
    ("AnamnesisStoreBasedOn", "STORE_BASED_ON"),
]

PROTOCOLS = [
    ("ProtocolSeedCategory", "SEED_CATEGORY"),
    ("ProtocolSeedProtocols", "SEED_PROTOCOLS"),
    ("ProtocolSeedLoinc", "SEED_PROTOCOL_LOINC"),
    ("ProtocolSeedSnomed", "SEED_PROTOCOL_SNOMED"),
    ("ProtocolSeedItems", "SEED_ITEMS"),
    ("ProtocolSeedItemLoinc", "SEED_ITEM_LOINC"),
    ("ProtocolSeedItemSnomed", "SEED_ITEM_SNOMED"),
    ("ProtocolStoreResponse", "STORE_RESPONSE"),
    ("ProtocolStoreAnswerCodes", "STORE_ANSWER_CODES"),
    ("ProtocolStorePrefilledFrom", "STORE_PREFILLED_FROM"),
    ("ProtocolStoreResponseLinks", "STORE_RESPONSE_LINKS"),
    ("ProtocolStoreDerived", "STORE_DERIVED"),
    ("ProtocolLatestAnswers", "LATEST_ANSWERS"),
    ("ProtocolResponses", "RESPONSES"),
]

ASSESSMENT = [
    ("AssessmentStore", "STORE_ASSESSMENT"),
    ("AssessmentStoreAbout", "STORE_FINDING_ABOUT"),
    ("AssessmentStoreRisks", "STORE_FINDING_RISKS"),
    ("AssessmentStoreBasedOn", "STORE_ASSESSMENT_BASED_ON"),
    ("AssessmentList", "ASSESSMENTS"),
]

GUIDELINES = [
    ("GuidelineVersions", "GUIDELINE_VERSIONS"),
    ("GuidelinePruneRecommendations", "PRUNE_RECOMMENDATIONS"),
    ("GuidelineStoreRecommendations", "STORE_RECOMMENDATIONS"),
    ("GuidelineUnlinkMentions", "UNLINK_RECOMMENDATION_MENTIONS"),
    ("GuidelineStoreMentions", "STORE_RECOMMENDATION_MENTIONS"),
    ("GuidelineStoreScores", "STORE_RECOMMENDATION_SCORES"),
    ("GuidelineUnlinkQuestions", "UNLINK_RECOMMENDATION_QUESTIONS"),
    ("GuidelineStoreQuestions", "STORE_RECOMMENDATION_QUESTIONS"),
    ("GuidelineQuestionsForMe", "QUESTIONS_FOR_ME"),
]

LETTER = [
    ("LetterPatient", "PATIENT"),
    ("LetterLabValues", "LAB_VALUES"),
    ("LetterDeviceValues", "DEVICE_VALUES"),
    ("LetterRanges", "RANGES"),
    ("LetterRisks", "RISKS"),
    ("LetterRiskLinks", "RISK_LINKS"),
    ("LetterAnswers", "ANSWERS"),
]

STATEMENTS = [
    ("DeleteReport", "DELETE_REPORT"),
    ("UpsertReport", "UPSERT_REPORT"),
    ("UpsertObservations", "UPSERT_OBSERVATIONS"),
    ("UnlinkSameMeasurements", "UNLINK_SAME_MEASUREMENTS"),
    ("LinkSameMeasurements", "LINK_SAME_MEASUREMENTS"),
    ("ReplaceWearables", "REPLACE_WEARABLES"),
    ("UpsertWearables", "UPSERT_WEARABLES"),
]


def cs_raw(text: str, indent: int) -> str:
    """Render a C# multi-line raw string literal with safe quote fence length."""
    runs = [len(m.group(0)) for m in re.finditer(r'"+', text)]
    fence = '"' * max(3, (max(runs) + 1) if runs else 3)
    pad = " " * indent
    body = "\n".join((pad + line) if line.strip() else "" for line in text.splitlines())
    return f"{fence}\n{body}\n{pad}{fence}"


def cs_string(s: str) -> str:
    escaped = (
        s.replace("\\", "\\\\")
        .replace('"', '\\"')
        .replace("\r", "\\r")
        .replace("\n", "\\n")
        .replace("\t", "\\t")
    )
    return f'"{escaped}"'


def render_cypher() -> str:
    out = [
        "// <auto-generated>",
        "// Generated by scripts/gen_csharp_cypher.py from health_graph/{schema,omop}.cypher,",
        "// store.py, queries.py and domain modules. Do not edit manually.",
        "// </auto-generated>",
        "#nullable enable",
        "",
        "using System.Collections.Generic;",
        "",
        "namespace Klarbefund.Windows.HealthGraph;",
        "",
        "public static class Cypher",
        "{",
        f"    public const string Schema = {cs_raw((ROOT / 'health_graph/schema.cypher').read_text(encoding='utf-8').rstrip(), 4)};",
        "",
        f"    public const string Omop = {cs_raw((ROOT / 'health_graph/omop.cypher').read_text(encoding='utf-8').rstrip(), 4)};",
    ]

    groups = [
        (STATEMENTS, store),
        (KNOWLEDGE, knowledge),
        (ANAMNESIS, anamnesis),
        (PROTOCOLS, protocols),
        (ASSESSMENT, assessment),
        (LETTER, letter),
        (GUIDELINES, guidelines),
    ]
    for mapping, module in groups:
        for cs_name, py_name in mapping:
            text = textwrap.dedent(getattr(module, py_name)).strip()
            out += ["", f"    public const string {cs_name} = {cs_raw(text, 4)};"]

    out += [
        "}",
        "",
        "public static class AssessmentRules",
        "{",
        "    public static readonly IReadOnlyDictionary<string, string> Kinds = new Dictionary<string, string>",
        "    {",
    ]
    for k, v in assessment.KINDS.items():
        out.append(f"        [{cs_string(k)}] = {cs_string(v)},")
    out += [
        "    };",
        f"    public static readonly string[] KindOrder = [{', '.join(cs_string(k) for k in assessment.KINDS)}];",
        f"    public static readonly string[] Severities = [{', '.join(cs_string(s) for s in assessment.SEVERITIES)}];",
        f"    public const int MaxFindings = {assessment.MAX_FINDINGS};",
        f"    public const int MaxTitle = {assessment.MAX_TITLE};",
        f"    public const int MaxText = {assessment.MAX_TEXT};",
        f"    public const int MaxSummary = {assessment.MAX_SUMMARY};",
        "}",
        "",
        "public static class GuidelineRules",
        "{",
        f"    public const string SchemaVersion = {cs_string(guidelines.SCHEMA_VERSION)};",
        f"    public static readonly HashSet<string> RecordFields = [{', '.join(cs_string(f) for f in sorted(guidelines.RECORD_FIELDS))}];",
        f"    public static readonly string[] Grades = [{', '.join(cs_string(g) for g in guidelines.ALLOWED_GRADES)}];",
        f"    public const string IdPattern = {cs_string(guidelines.ID_RE.pattern)};",
        f"    public const string LoincPattern = {cs_string(guidelines.LOINC_RE.pattern)};",
        f"    public const string QuestionPattern = {cs_string(guidelines.QUESTION_RE.pattern)};",
        f"    public const string CodePattern = {cs_string(guidelines.CODE_RE.pattern)};",
        f"    public static readonly string[] CodeSystems = [{', '.join(cs_string(c) for c in guidelines.CODE_SYSTEMS)}];",
        f"    public const int MaxText = {guidelines.MAX_TEXT};",
        "}",
        "",
        "public sealed record NamedQuery(string Description, string Cypher);",
        "",
        "public static class Queries",
        "{",
        "    public static readonly IReadOnlyDictionary<string, NamedQuery> All = new Dictionary<string, NamedQuery>",
        "    {",
    ]
    for name, (description, cypher) in QUERIES.items():
        out += [
            f"        [{cs_string(name)}] = new(",
            f"            {cs_string(description)},",
            f"            {cs_raw(textwrap.dedent(cypher).strip(), 12)}),",
        ]
    out += [
        "    };",
        "}",
        "",
    ]
    return "\n".join(out)


def render_knowledge() -> str:
    data = {
        "risks": knowledge.HEALTH_RISKS,
        "scores": knowledge.RISK_SCORES,
        "markers": knowledge._marker_rows(),
        "ranges": knowledge._range_rows(),
        "rangeIds": [r["id"] for r in knowledge._range_rows()],
        "rangeSources": knowledge._range_source_rows(),
        "studies": knowledge._study_rows(),
        "citations": knowledge._citation_rows(),
        "examines": knowledge._examines_rows(),
        "informs": knowledge._informs_rows(),
        "about": knowledge._about_rows(),
        "links": knowledge.RISK_LINKS,
        "afterCutoff": knowledge.evidence.after_cutoff_rows(),
        "disagrees": knowledge.evidence.disagree_rows(),
        "questions": knowledge.evidence.question_rows(),
        "bearsOn": knowledge.evidence.bears_on_rows(),
    }
    source = json.loads((ROOT / "health_graph/reference_ranges.json").read_text(encoding="utf-8"))["source"]
    blob = json.dumps(data, ensure_ascii=False, sort_keys=True, indent=1)
    return "\n".join([
        "// <auto-generated>",
        "// Generated by scripts/gen_csharp_cypher.py from health_graph/knowledge.py and reference_ranges.json.",
        "// </auto-generated>",
        "#nullable enable",
        "",
        "namespace Klarbefund.Windows.HealthGraph;",
        "",
        "public static class KnowledgeData",
        "{",
        f"    public const string Fingerprint = {cs_string(knowledge.fingerprint())};",
        f"    public const string RangesSource = {cs_string(source)};",
        f"    public const string Json = {cs_raw(blob, 4)};",
        "}",
        "",
    ])


def render_anamnesis() -> str:
    data = {
        "questionnaire": anamnesis.QUESTIONNAIRE,
        "groups": anamnesis.GROUPS,
        "items": anamnesis.ITEMS,
        "rules": anamnesis.RULES,
        "itemRows": anamnesis._item_rows(),
        "limits": {
            "oldDays": anamnesis.OLD_DAYS,
            "answerDays": anamnesis.ANSWER_DAYS,
            "near": anamnesis.NEAR,
            "fib4Days": anamnesis.FIB4_DAYS,
        },
        "de": german.ANAMNESIS | {"questions": german.QUESTIONS},
    }
    blob = json.dumps(data, ensure_ascii=False, sort_keys=True, indent=1)
    return "\n".join([
        "// <auto-generated>",
        "// Generated by scripts/gen_csharp_cypher.py from health_graph/anamnesis.py and german.py.",
        "// </auto-generated>",
        "#nullable enable",
        "",
        "namespace Klarbefund.Windows.HealthGraph;",
        "",
        "public static class AnamnesisData",
        "{",
        f"    public const string Json = {cs_raw(blob, 4)};",
        "}",
        "",
    ])


def render_protocols() -> str:
    data = protocols.swift_data()
    data["de"] = german.PROTOCOLS
    blob = json.dumps(data, ensure_ascii=False, sort_keys=True, indent=1)
    return "\n".join([
        "// <auto-generated>",
        "// Generated by scripts/gen_csharp_cypher.py from health_graph/protocols.py and german.py.",
        "// </auto-generated>",
        "#nullable enable",
        "",
        "namespace Klarbefund.Windows.HealthGraph;",
        "",
        "public static class ProtocolData",
        "{",
        f"    public const string Version = {cs_string(protocols.version())};",
        f"    public const string Json = {cs_raw(blob, 4)};",
        "}",
        "",
    ])


def main() -> int:
    outputs = [
        (CYPHER_OUT, render_cypher()),
        (KNOWLEDGE_OUT, render_knowledge()),
        (ANAMNESIS_OUT, render_anamnesis()),
        (PROTOCOLS_OUT, render_protocols()),
    ]
    if "--check" in sys.argv:
        stale = [
            o for o, text in outputs
            if not o.exists() or o.read_text(encoding="utf-8") != text
        ]
        for o in stale:
            print(f"{o.relative_to(ROOT)} is stale: run python scripts/gen_csharp_cypher.py")
        if stale:
            return 1
        print("Cypher.g.cs, KnowledgeData.g.cs, AnamnesisData.g.cs and ProtocolData.g.cs are current")
        return 0

    GEN_DIR.mkdir(parents=True, exist_ok=True)
    for o, text in outputs:
        with o.open("w", encoding="utf-8", newline="\n") as fh:
            fh.write(text)
        print(f"wrote {o.relative_to(ROOT)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
