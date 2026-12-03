#!/usr/bin/env python3
"""Writes apps/android/health-graph generated Kotlin files and JSON resources from Python sources.

The Cypher and reference datasets the Android :health-graph module runs match the Python
reference verbatim: schema.cypher, omop.cypher, store.py, queries.py, knowledge.py,
anamnesis.py, protocols.py, assessment.py, guidelines.py, letter.py, and german.py.

    python scripts/gen_kotlin_cypher.py            # write generated Kotlin + resource files
    python scripts/gen_kotlin_cypher.py --check    # exit 1 when any file is stale
"""
from __future__ import annotations

import json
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

GEN_DIR = ROOT / "apps/android/health-graph/src/main/kotlin/red/mabu/klarbefund/healthgraph/generated"
RES_DIR = ROOT / "apps/android/health-graph/src/main/resources/red/mabu/klarbefund/healthgraph"
RES_PKG = "/red/mabu/klarbefund/healthgraph"

CYPHER_OUT = GEN_DIR / "Cypher.g.kt"
KNOWLEDGE_KT = GEN_DIR / "KnowledgeData.g.kt"
ANAMNESIS_KT = GEN_DIR / "AnamnesisData.g.kt"
PROTOCOLS_KT = GEN_DIR / "ProtocolData.g.kt"
KNOWLEDGE_JSON = RES_DIR / "knowledge_data.json"
ANAMNESIS_JSON = RES_DIR / "anamnesis_data.json"
PROTOCOLS_JSON = RES_DIR / "protocol_data.json"

KNOWLEDGE = [
    ("SEED_RISKS", "SEED_RISKS"),
    ("SEED_SCORES", "SEED_SCORES"),
    ("SEED_MARKERS", "SEED_MARKERS"),
    ("SEED_PRUNE_RANGES", "SEED_PRUNE_RANGES"),
    ("SEED_RANGES", "SEED_RANGES"),
    ("SEED_RANGE_SOURCES", "SEED_RANGE_SOURCES"),
    ("SEED_STUDIES", "SEED_STUDIES"),
    ("SEED_STUDY_CITATIONS", "SEED_STUDY_CITATIONS"),
    ("SEED_STUDY_MARKERS", "SEED_STUDY_MARKERS"),
    ("SEED_STUDY_SCORES", "SEED_STUDY_SCORES"),
    ("SEED_RISK_LINKS", "SEED_RISK_LINKS"),
    ("SEED_STUDY_RISKS", "SEED_STUDY_RISKS"),
    ("SEED_STUDY_AFTER_CUTOFF", "SEED_STUDY_AFTER_CUTOFF"),
    ("SEED_STUDY_DISAGREES", "SEED_STUDY_DISAGREES"),
    ("SEED_QUESTIONS", "SEED_QUESTIONS"),
    ("SEED_STUDY_QUESTIONS", "SEED_STUDY_QUESTIONS"),
    ("SEED_VERSION", "SEED_VERSION"),
]

ANAMNESIS = [
    ("ANAMNESIS_FINDINGS", "FINDINGS"),
    ("ANAMNESIS_FACTS", "FACTS"),
    ("ANAMNESIS_ANSWERED", "ANSWERED"),
    ("ANAMNESIS_FIB4", "FIB4"),
    ("ANAMNESIS_STORED_FIB4", "STORED_FIB4"),
    ("ANAMNESIS_EXERCISE_BP", "EXERCISE_BP"),
    ("ANAMNESIS_SPO2", "SPO2"),
    ("ANAMNESIS_SEED", "SEED_QUESTIONNAIRE"),
    ("ANAMNESIS_STORE_RESPONSE", "STORE_RESPONSE"),
    ("ANAMNESIS_STORE_BASED_ON", "STORE_BASED_ON"),
]

PROTOCOLS = [
    ("PROTOCOL_SEED_CATEGORY", "SEED_CATEGORY"),
    ("PROTOCOL_SEED_PROTOCOLS", "SEED_PROTOCOLS"),
    ("PROTOCOL_SEED_LOINC", "SEED_PROTOCOL_LOINC"),
    ("PROTOCOL_SEED_SNOMED", "SEED_PROTOCOL_SNOMED"),
    ("PROTOCOL_SEED_ITEMS", "SEED_ITEMS"),
    ("PROTOCOL_SEED_ITEM_LOINC", "SEED_ITEM_LOINC"),
    ("PROTOCOL_SEED_ITEM_SNOMED", "SEED_ITEM_SNOMED"),
    ("PROTOCOL_STORE_RESPONSE", "STORE_RESPONSE"),
    ("PROTOCOL_STORE_ANSWER_CODES", "STORE_ANSWER_CODES"),
    ("PROTOCOL_STORE_PREFILLED_FROM", "STORE_PREFILLED_FROM"),
    ("PROTOCOL_STORE_RESPONSE_LINKS", "STORE_RESPONSE_LINKS"),
    ("PROTOCOL_STORE_DERIVED", "STORE_DERIVED"),
    ("PROTOCOL_LATEST_ANSWERS", "LATEST_ANSWERS"),
    ("PROTOCOL_RESPONSES", "RESPONSES"),
]

ASSESSMENT = [
    ("ASSESSMENT_STORE", "STORE_ASSESSMENT"),
    ("ASSESSMENT_STORE_ABOUT", "STORE_FINDING_ABOUT"),
    ("ASSESSMENT_STORE_RISKS", "STORE_FINDING_RISKS"),
    ("ASSESSMENT_STORE_BASED_ON", "STORE_ASSESSMENT_BASED_ON"),
    ("ASSESSMENT_LIST", "ASSESSMENTS"),
]

GUIDELINES = [
    ("GUIDELINE_VERSIONS", "GUIDELINE_VERSIONS"),
    ("GUIDELINE_PRUNE_RECOMMENDATIONS", "PRUNE_RECOMMENDATIONS"),
    ("GUIDELINE_STORE_RECOMMENDATIONS", "STORE_RECOMMENDATIONS"),
    ("GUIDELINE_UNLINK_MENTIONS", "UNLINK_RECOMMENDATION_MENTIONS"),
    ("GUIDELINE_STORE_MENTIONS", "STORE_RECOMMENDATION_MENTIONS"),
    ("GUIDELINE_STORE_SCORES", "STORE_RECOMMENDATION_SCORES"),
    ("GUIDELINE_UNLINK_QUESTIONS", "UNLINK_RECOMMENDATION_QUESTIONS"),
    ("GUIDELINE_STORE_QUESTIONS", "STORE_RECOMMENDATION_QUESTIONS"),
    ("GUIDELINE_QUESTIONS_FOR_ME", "QUESTIONS_FOR_ME"),
]

LETTER = [
    ("LETTER_PATIENT", "PATIENT"),
    ("LETTER_LAB_VALUES", "LAB_VALUES"),
    ("LETTER_DEVICE_VALUES", "DEVICE_VALUES"),
    ("LETTER_RANGES", "RANGES"),
    ("LETTER_RISKS", "RISKS"),
    ("LETTER_RISK_LINKS", "RISK_LINKS"),
    ("LETTER_ANSWERS", "ANSWERS"),
]

STATEMENTS = [
    ("DELETE_REPORT", "DELETE_REPORT"),
    ("UPSERT_REPORT", "UPSERT_REPORT"),
    ("UPSERT_OBSERVATIONS", "UPSERT_OBSERVATIONS"),
    ("UNLINK_SAME_MEASUREMENTS", "UNLINK_SAME_MEASUREMENTS"),
    ("LINK_SAME_MEASUREMENTS", "LINK_SAME_MEASUREMENTS"),
    ("REPLACE_WEARABLES", "REPLACE_WEARABLES"),
    ("UPSERT_WEARABLES", "UPSERT_WEARABLES"),
]


def kt_string(s: str) -> str:
    """Render a Kotlin single-line compile-time safe string literal ($ escaped as \\$)."""
    escaped = (
        s.replace("\\", "\\\\")
        .replace('"', '\\"')
        .replace("$", "\\$")
        .replace("\r", "\\r")
        .replace("\n", "\\n")
        .replace("\t", "\\t")
    )
    return f'"{escaped}"'


def kt_multiline(text: str, indent: int) -> str:
    """Render a Kotlin compile-time constant string across readable escaped lines."""
    lines = text.splitlines(keepends=True)
    if not lines:
        return '""'
    if len(lines) == 1:
        return kt_string(lines[0])
    pad = " " * indent
    return f"\n{pad}".join(
        f"{kt_string(line)} +" if i < len(lines) - 1 else kt_string(line)
        for i, line in enumerate(lines)
    )


def render_cypher() -> str:
    out = [
        "// <auto-generated>",
        "// Generated by scripts/gen_kotlin_cypher.py from health_graph/{schema,omop}.cypher,",
        "// store.py, queries.py and domain modules. Do not edit manually.",
        "// </auto-generated>",
        "package red.mabu.klarbefund.healthgraph.generated",
        "",
        "object Cypher {",
        f"    const val SCHEMA: String = {kt_multiline((ROOT / 'health_graph/schema.cypher').read_text(encoding='utf-8').rstrip(), 8)}",
        "",
        f"    const val OMOP: String = {kt_multiline((ROOT / 'health_graph/omop.cypher').read_text(encoding='utf-8').rstrip(), 8)}",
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
        for kt_name, py_name in mapping:
            text = textwrap.dedent(getattr(module, py_name)).strip()
            out += ["", f"    const val {kt_name}: String = {kt_multiline(text, 8)}"]

    out += [
        "}",
        "",
        "object AssessmentRules {",
        "    val KINDS: Map<String, String> = linkedMapOf(",
    ]
    for k, v in assessment.KINDS.items():
        out.append(f"        {kt_string(k)} to {kt_string(v)},")
    out += [
        "    )",
        f"    val KIND_ORDER: List<String> = listOf({', '.join(kt_string(k) for k in assessment.KINDS)})",
        f"    val SEVERITIES: List<String> = listOf({', '.join(kt_string(s) for s in assessment.SEVERITIES)})",
        f"    const val MAX_FINDINGS: Int = {assessment.MAX_FINDINGS}",
        f"    const val MAX_TITLE: Int = {assessment.MAX_TITLE}",
        f"    const val MAX_TEXT: Int = {assessment.MAX_TEXT}",
        f"    const val MAX_SUMMARY: Int = {assessment.MAX_SUMMARY}",
        "}",
        "",
        "object GuidelineRules {",
        f"    const val SCHEMA_VERSION: String = {kt_string(guidelines.SCHEMA_VERSION)}",
        f"    val RECORD_FIELDS: Set<String> = setOf({', '.join(kt_string(f) for f in sorted(guidelines.RECORD_FIELDS))})",
        f"    val GRADES: List<String> = listOf({', '.join(kt_string(g) for g in guidelines.ALLOWED_GRADES)})",
        f"    const val ID_PATTERN: String = {kt_string(guidelines.ID_RE.pattern)}",
        f"    const val LOINC_PATTERN: String = {kt_string(guidelines.LOINC_RE.pattern)}",
        f"    const val QUESTION_PATTERN: String = {kt_string(guidelines.QUESTION_RE.pattern)}",
        f"    const val CODE_PATTERN: String = {kt_string(guidelines.CODE_RE.pattern)}",
        f"    val CODE_SYSTEMS: List<String> = listOf({', '.join(kt_string(c) for c in guidelines.CODE_SYSTEMS)})",
        f"    const val MAX_TEXT: Int = {guidelines.MAX_TEXT}",
        "}",
        "",
        "data class NamedQuery(val description: String, val cypher: String)",
        "",
        "object Queries {",
        "    val ALL: Map<String, NamedQuery> = linkedMapOf(",
    ]
    for name, (description, cypher) in QUERIES.items():
        out += [
            f"        {kt_string(name)} to NamedQuery(",
            f"            description = {kt_string(description)},",
            f"            cypher = {kt_multiline(textwrap.dedent(cypher).strip(), 16)},",
            "        ),",
        ]
    out += [
        "    )",
        "}",
        "",
    ]
    return "\n".join(out)


def render_resource_loader(class_name: str, comment: str, resource_name: str, extra_consts: list[str]) -> str:
    lines = [
        "// <auto-generated>",
        f"// Generated by scripts/gen_kotlin_cypher.py from {comment}.",
        "// </auto-generated>",
        "package red.mabu.klarbefund.healthgraph.generated",
        "",
        f"object {class_name} {{",
    ]
    lines.extend(extra_consts)
    if extra_consts:
        lines.append("")
    lines += [
        f"    private const val RESOURCE_PATH = {kt_string(f'{RES_PKG}/{resource_name}')}",
        "",
        "    fun loadJson(): String {",
        f"        val stream = {class_name}::class.java.getResourceAsStream(RESOURCE_PATH)",
        '            ?: error("Missing packaged health graph resource: $RESOURCE_PATH")',
        "        return stream.bufferedReader(Charsets.UTF_8).use { it.readText() }",
        "    }",
        "}",
        "",
    ]
    return "\n".join(lines)


def render_knowledge_json() -> str:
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
    return json.dumps(data, ensure_ascii=False, sort_keys=True, separators=(",", ":")) + "\n"


def render_anamnesis_json() -> str:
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
    return json.dumps(data, ensure_ascii=False, sort_keys=True, separators=(",", ":")) + "\n"


def render_protocols_json() -> str:
    data = protocols.swift_data()
    data["de"] = german.PROTOCOLS
    return json.dumps(data, ensure_ascii=False, sort_keys=True, separators=(",", ":")) + "\n"


def main() -> int:
    source = json.loads((ROOT / "health_graph/reference_ranges.json").read_text(encoding="utf-8"))["source"]
    outputs = [
        (CYPHER_OUT, render_cypher()),
        (
            KNOWLEDGE_KT,
            render_resource_loader(
                "KnowledgeData",
                "health_graph/knowledge.py and reference_ranges.json",
                "knowledge_data.json",
                [
                    f"    const val FINGERPRINT: String = {kt_string(knowledge.fingerprint())}",
                    f"    const val RANGES_SOURCE: String = {kt_string(source)}",
                ],
            ),
        ),
        (
            ANAMNESIS_KT,
            render_resource_loader(
                "AnamnesisData",
                "health_graph/anamnesis.py and german.py",
                "anamnesis_data.json",
                [],
            ),
        ),
        (
            PROTOCOLS_KT,
            render_resource_loader(
                "ProtocolData",
                "health_graph/protocols.py and german.py",
                "protocol_data.json",
                [f"    const val VERSION: String = {kt_string(protocols.version())}"],
            ),
        ),
        (KNOWLEDGE_JSON, render_knowledge_json()),
        (ANAMNESIS_JSON, render_anamnesis_json()),
        (PROTOCOLS_JSON, render_protocols_json()),
    ]

    if "--check" in sys.argv:
        stale = [
            o for o, text in outputs
            if not o.exists() or o.read_text(encoding="utf-8") != text
        ]
        for o in stale:
            print(f"{o.relative_to(ROOT)} is stale: run python scripts/gen_kotlin_cypher.py")
        if stale:
            return 1
        print("Android generated Cypher and JSON resources are current")
        return 0

    GEN_DIR.mkdir(parents=True, exist_ok=True)
    RES_DIR.mkdir(parents=True, exist_ok=True)
    for o, text in outputs:
        with o.open("w", encoding="utf-8", newline="\n") as fh:
            fh.write(text)
        print(f"wrote {o.relative_to(ROOT)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
