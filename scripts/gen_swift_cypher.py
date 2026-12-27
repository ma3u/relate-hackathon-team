"""Writes swift/Sources/HealthGraph/Cypher.swift from the Python sources.

The Cypher the Swift library runs is the Python reference's, verbatim:
schema.cypher, omop.cypher, the statements in store.py and the named queries
in queries.py. CypherParityTests in the Swift package fails if they drift.

    python3 scripts/gen_swift_cypher.py            # write it
    python3 scripts/gen_swift_cypher.py --check    # exit 1 when it is stale
"""
import sys
import textwrap
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from health_graph import anamnesis, assessment, german, guidelines, knowledge, letter, protocols, store  # noqa: E402
from health_graph.queries import QUERIES  # noqa: E402

OUT = ROOT / "swift/Sources/HealthGraph/Cypher.swift"
KNOWLEDGE_OUT = ROOT / "swift/Sources/HealthGraph/KnowledgeData.swift"
ANAMNESIS_OUT = ROOT / "swift/Sources/HealthGraph/AnamnesisData.swift"
PROTOCOLS_OUT = ROOT / "swift/Sources/HealthGraph/ProtocolData.swift"

# Swift name -> knowledge.py constant: the knowledge layer's seed.
KNOWLEDGE = [
    ("seedRisks", "SEED_RISKS"),
    ("seedScores", "SEED_SCORES"),
    ("seedMarkers", "SEED_MARKERS"),
    ("seedPruneRanges", "SEED_PRUNE_RANGES"),
    ("seedRanges", "SEED_RANGES"),
    ("seedRangeSources", "SEED_RANGE_SOURCES"),
    ("seedStudies", "SEED_STUDIES"),
    ("seedStudyCitations", "SEED_STUDY_CITATIONS"),
    ("seedStudyMarkers", "SEED_STUDY_MARKERS"),
    ("seedStudyScores", "SEED_STUDY_SCORES"),
    ("seedRiskLinks", "SEED_RISK_LINKS"),
    ("seedStudyRisks", "SEED_STUDY_RISKS"),
    ("seedStudyAfterCutoff", "SEED_STUDY_AFTER_CUTOFF"),
    ("seedStudyDisagrees", "SEED_STUDY_DISAGREES"),
    ("seedQuestions", "SEED_QUESTIONS"),
    ("seedStudyQuestions", "SEED_STUDY_QUESTIONS"),
    ("seedVersion", "SEED_VERSION"),
]

# Swift name -> anamnesis.py constant: the finder and the answers.
ANAMNESIS = [
    ("anamnesisFindings", "FINDINGS"),
    ("anamnesisFacts", "FACTS"),
    ("anamnesisAnswered", "ANSWERED"),
    ("anamnesisFib4", "FIB4"),
    ("anamnesisStoredFib4", "STORED_FIB4"),
    ("anamnesisExerciseBp", "EXERCISE_BP"),
    ("anamnesisSpo2", "SPO2"),
    ("anamnesisSeed", "SEED_QUESTIONNAIRE"),
    ("anamnesisStoreResponse", "STORE_RESPONSE"),
    ("anamnesisStoreBasedOn", "STORE_BASED_ON"),
]

# Swift name -> protocols.py constant: the anamnesis protocols' seed and answers.
PROTOCOLS = [
    ("protocolSeedCategory", "SEED_CATEGORY"),
    ("protocolSeedProtocols", "SEED_PROTOCOLS"),
    ("protocolSeedLoinc", "SEED_PROTOCOL_LOINC"),
    ("protocolSeedSnomed", "SEED_PROTOCOL_SNOMED"),
    ("protocolSeedItems", "SEED_ITEMS"),
    ("protocolSeedItemLoinc", "SEED_ITEM_LOINC"),
    ("protocolSeedItemSnomed", "SEED_ITEM_SNOMED"),
    ("protocolStoreResponse", "STORE_RESPONSE"),
    ("protocolStoreAnswerCodes", "STORE_ANSWER_CODES"),
    ("protocolStorePrefilledFrom", "STORE_PREFILLED_FROM"),
    ("protocolStoreResponseLinks", "STORE_RESPONSE_LINKS"),
    ("protocolStoreDerived", "STORE_DERIVED"),
    ("protocolLatestAnswers", "LATEST_ANSWERS"),
    ("protocolResponses", "RESPONSES"),
    ("protocolNewest", "NEWEST"),
    ("protocolDeviceMean", "DEVICE_MEAN"),
]

# Swift name -> assessment.py constant: what a reading concluded, linked to its values.
ASSESSMENT = [
    ("assessmentStore", "STORE_ASSESSMENT"),
    ("assessmentStoreAbout", "STORE_FINDING_ABOUT"),
    ("assessmentStoreRisks", "STORE_FINDING_RISKS"),
    ("assessmentStoreBasedOn", "STORE_ASSESSMENT_BASED_ON"),
    ("assessmentList", "ASSESSMENTS"),
]

# Swift name -> guidelines.py constant: a guideline's recommendations (facts, no text), linked to lab values.
GUIDELINES = [
    ("guidelineVersions", "GUIDELINE_VERSIONS"),
    ("guidelinePruneRecommendations", "PRUNE_RECOMMENDATIONS"),
    ("guidelineStoreRecommendations", "STORE_RECOMMENDATIONS"),
    ("guidelineUnlinkMentions", "UNLINK_RECOMMENDATION_MENTIONS"),
    ("guidelineStoreMentions", "STORE_RECOMMENDATION_MENTIONS"),
    ("guidelineStoreScores", "STORE_RECOMMENDATION_SCORES"),
    ("guidelineUnlinkQuestions", "UNLINK_RECOMMENDATION_QUESTIONS"),
    ("guidelineStoreQuestions", "STORE_RECOMMENDATION_QUESTIONS"),
    ("guidelineQuestionsForMe", "QUESTIONS_FOR_ME"),
]

# Swift name -> letter.py constant: what the doctor's letter reads.
LETTER = [
    ("letterPatient", "PATIENT"),
    ("letterLabValues", "LAB_VALUES"),
    ("letterDeviceValues", "DEVICE_VALUES"),
    ("letterRanges", "RANGES"),
    ("letterRisks", "RISKS"),
    ("letterRiskLinks", "RISK_LINKS"),
    ("letterAnswers", "ANSWERS"),
]

# Swift name -> store.py constant, in the order they run.
STATEMENTS = [
    ("deleteReport", "DELETE_REPORT"),
    ("upsertReport", "UPSERT_REPORT"),
    ("upsertObservations", "UPSERT_OBSERVATIONS"),
    ("unlinkSameMeasurements", "UNLINK_SAME_MEASUREMENTS"),
    ("linkSameMeasurements", "LINK_SAME_MEASUREMENTS"),
    ("replaceWearables", "REPLACE_WEARABLES"),
    ("upsertWearables", "UPSERT_WEARABLES"),
]


def raw(text: str, indent: int) -> str:
    """A Swift raw multi-line string literal holding `text`."""
    pad = " " * indent
    body = "\n".join((pad + line) if line.strip() else "" for line in text.splitlines())
    return f'#"""\n{body}\n{pad}"""#'


def swift_string(s: str) -> str:
    return '"' + s.replace("\\", "\\\\").replace('"', '\\"') + '"'


def render() -> str:
    out = [
        "// Generated by scripts/gen_swift_cypher.py from health_graph/{schema,omop}.cypher,",
        "// store.py and queries.py. Do not edit: change the Python and run the script.",
        "// The parity test (CypherParityTests) fails if the two drift apart.",
        "// swiftlint:disable line_length",
        "",
        "enum Cypher {",
        f"  static let schema = {raw((ROOT / 'health_graph/schema.cypher').read_text().rstrip(), 2)}",
        "",
        f"  static let omop = {raw((ROOT / 'health_graph/omop.cypher').read_text().rstrip(), 2)}",
    ]
    for swift, py in STATEMENTS:
        text = textwrap.dedent(getattr(store, py)).strip()
        out += ["", f"  static let {swift} = {raw(text, 2)}"]
    for swift, py in KNOWLEDGE:
        text = textwrap.dedent(getattr(knowledge, py)).strip()
        out += ["", f"  static let {swift} = {raw(text, 2)}"]
    for swift, py in ANAMNESIS:
        text = textwrap.dedent(getattr(anamnesis, py)).strip()
        out += ["", f"  static let {swift} = {raw(text, 2)}"]
    for swift, py in PROTOCOLS:
        text = textwrap.dedent(getattr(protocols, py)).strip()
        out += ["", f"  static let {swift} = {raw(text, 2)}"]
    for swift, py in ASSESSMENT:
        text = textwrap.dedent(getattr(assessment, py)).strip()
        out += ["", f"  static let {swift} = {raw(text, 2)}"]
    for swift, py in LETTER:
        text = textwrap.dedent(getattr(letter, py)).strip()
        out += ["", f"  static let {swift} = {raw(text, 2)}"]
    for swift, py in GUIDELINES:
        text = textwrap.dedent(getattr(guidelines, py)).strip()
        out += ["", f"  static let {swift} = {raw(text, 2)}"]
    kinds = ", ".join(f"{swift_string(k)}: {swift_string(v)}" for k, v in assessment.KINDS.items())
    out += [
        "}",
        "",
        "/// The rules an assessment follows (assessment.py): its finding kinds, severities and limits.",
        "public enum AssessmentRules {",
        f"  public static let kinds: [String: String] = [{kinds}]",
        f"  public static let kindOrder: [String] = [{', '.join(swift_string(k) for k in assessment.KINDS)}]",
        f"  public static let severities: [String] = [{', '.join(swift_string(x) for x in assessment.SEVERITIES)}]",
        f"  public static let maxFindings = {assessment.MAX_FINDINGS}",
        f"  public static let maxTitle = {assessment.MAX_TITLE}",
        f"  public static let maxText = {assessment.MAX_TEXT}",
        f"  public static let maxSummary = {assessment.MAX_SUMMARY}",
        "}",
        "",
        "/// The rules a guideline artefact follows (guidelines.py): the fields a record may carry and its limits.",
        "public enum GuidelineRules {",
        f"  public static let schemaVersion = {swift_string(guidelines.SCHEMA_VERSION)}",
        f"  public static let recordFields: Set<String> = [{', '.join(swift_string(f) for f in sorted(guidelines.RECORD_FIELDS))}]",
        f"  public static let grades: [String] = [{', '.join(swift_string(g) for g in guidelines.ALLOWED_GRADES)}]",
        f"  public static let idPattern = {swift_string(guidelines.ID_RE.pattern)}",
        f"  public static let loincPattern = {swift_string(guidelines.LOINC_RE.pattern)}",
        f"  public static let questionPattern = {swift_string(guidelines.QUESTION_RE.pattern)}",
        f"  public static let codePattern = {swift_string(guidelines.CODE_RE.pattern)}",
        f"  public static let codeSystems: [String] = [{', '.join(swift_string(c) for c in guidelines.CODE_SYSTEMS)}]",
        f"  public static let maxText = {guidelines.MAX_TEXT}",
    ]
    out += [
        "}",
        "",
        "/// Named read-only queries (CLI, tests, the app). Same as health_graph/queries.py.",
        "public enum Queries {",
        "  public static let all: [String: (description: String, cypher: String)] = [",
    ]
    for name, (description, cypher) in QUERIES.items():
        out += [
            f"    {swift_string(name)}: (",
            f"      {swift_string(description)},",
            f"      {raw(textwrap.dedent(cypher).strip(), 6)}),",
        ]
    out += ["  ]", "}", ""]
    return "\n".join(out)


def render_knowledge() -> str:
    """The knowledge layer's facts (risks, scores, markers, ranges, studies, risk links) as JSON in Swift."""
    import json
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
    source = json.loads((ROOT / "health_graph/reference_ranges.json").read_text())["source"]
    blob = json.dumps(data, ensure_ascii=False, sort_keys=True, indent=1)
    return "\n".join([
        "// Generated by scripts/gen_swift_cypher.py from health_graph/knowledge.py and",
        "// reference_ranges.json. Do not edit: change the Python and run the script.",
        "// swiftlint:disable line_length",
        "",
        "enum KnowledgeData {",
        f"  static let fingerprint = {swift_string(knowledge.fingerprint())}",
        f"  static let rangesSource = {swift_string(source)}",
        f"  static let json = {raw(blob, 2)}",
        "}",
        "",
    ])


def render_anamnesis() -> str:
    """The anamnesis rules, questions and analyte groups (and their German texts) as JSON in Swift."""
    import json
    data = {
        "questionnaire": anamnesis.QUESTIONNAIRE,
        "groups": anamnesis.GROUPS,
        "items": anamnesis.ITEMS,
        "rules": anamnesis.RULES,
        "itemRows": anamnesis._item_rows(),
        "limits": {"oldDays": anamnesis.OLD_DAYS, "answerDays": anamnesis.ANSWER_DAYS,
                   "near": anamnesis.NEAR, "fib4Days": anamnesis.FIB4_DAYS},
        # the German texts, by linkId, option code and rule id; the clinical questions' topics and notes by id
        "de": german.ANAMNESIS | {"questions": german.QUESTIONS},
    }
    blob = json.dumps(data, ensure_ascii=False, sort_keys=True, indent=1)
    return "\n".join([
        "// Generated by scripts/gen_swift_cypher.py from health_graph/anamnesis.py and german.py.",
        "// Do not edit: change the Python and run the script.",
        "// swiftlint:disable line_length",
        "",
        "enum AnamnesisData {",
        f"  static let json = {raw(blob, 2)}",
        "}",
        "",
    ])


def render_protocols() -> str:
    """The anamnesis protocols (definitions, seed rows, SNOMED CT codes, German texts) as JSON in Swift."""
    import json
    data = protocols.swift_data()
    data["de"] = german.PROTOCOLS  # display texts only: the seed and its version do not change
    blob = json.dumps(data, ensure_ascii=False, sort_keys=True, indent=1)
    return "\n".join([
        "// Generated by scripts/gen_swift_cypher.py from health_graph/protocols.py and german.py.",
        "// Do not edit: change the Python and run the script.",
        "// swiftlint:disable line_length",
        "",
        "enum ProtocolData {",
        f"  static let version = {swift_string(protocols.version())}",
        f"  static let json = {raw(blob, 2)}",
        "}",
        "",
    ])


if __name__ == "__main__":
    outputs = [(OUT, render()), (KNOWLEDGE_OUT, render_knowledge()), (ANAMNESIS_OUT, render_anamnesis()),
               (PROTOCOLS_OUT, render_protocols())]
    if "--check" in sys.argv:
        stale = [o for o, text in outputs if not o.exists() or o.read_text() != text]
        for o in stale:
            print(f"{o.relative_to(ROOT)} is stale: run python3 scripts/gen_swift_cypher.py")
        if stale:
            sys.exit(1)
        print("Cypher.swift, KnowledgeData.swift, AnamnesisData.swift and ProtocolData.swift are current")
    else:
        for o, text in outputs:
            o.write_text(text)
            print(f"wrote {o.relative_to(ROOT)}")
