#nullable enable

using System.Text;

namespace Klarbefund.Windows.AppCore;

public sealed record McpToolSpec(
    string Name,
    string Title,
    string Summary,
    string Description,
    bool ReadOnlyHint,
    bool DestructiveHint,
    bool IdempotentHint,
    Dictionary<string, object?> InputSchema);

public sealed record McpPromptArgument(
    string Name,
    string Description,
    bool Required = false);

public sealed record McpPromptSpec(
    string Name,
    string Group,
    string Title,
    string Description,
    IReadOnlyList<McpPromptArgument> Arguments,
    string Template);

public sealed record McpGuideSpec(
    string Uri,
    string Name,
    string Title,
    string Description,
    string MimeType,
    string Content);

/// <summary>
/// Shared catalog of Klarbefund's read-mostly health graph MCP surface:
/// 8 tools, 28 prompts in 6 groups, and 8 documentation guides (<c>klarbefund://guide/*</c>),
/// shared cleanly between <c>Klarbefund.Mcp</c> (stdio server) and the WinUI capabilities UI.
/// </summary>
public static class McpCatalog
{
    public const string ServerName = "klarbefund-health";
    public const string ServerTitle = "Klarbefund Health Graph";

    public const string GroundingRules = """
    Rules for answering from this graph:
    1. Quote exact numbers, units, dates, lab names, and printed source lines returned by the tools.
    2. Filter copies via `o.duplicateOf IS NULL` when counting or averaging lab results.
    3. Never convert units or compare measurements across incompatible units unless explicit conversion is verified.
    4. Never diagnose or prescribe: present facts, guideline/reference distinctions, and questions for the person's doctor.
    5. Before calling save_anamnesis_answers, save_protocol_answers, or save_assessment, show the exact answers or findings and get explicit confirmation.
    """;

    public static IReadOnlyList<McpToolSpec> Tools { get; } =
    [
        new(
            "get_schema",
            "Graph schema",
            "Node labels, relationship types, counts, and sample property keys",
            "Returns the labels, relationship types, node counts, and patient demographics (no PII) present in the read-only health graph snapshot.",
            ReadOnlyHint: true,
            DestructiveHint: false,
            IdempotentHint: true,
            new Dictionary<string, object?>
            {
                ["type"] = "object",
                ["properties"] = new Dictionary<string, object?>(),
                ["additionalProperties"] = false,
            }),
        new(
            "read_cypher",
            "Read Cypher",
            "Run one read-only openCypher query (max 500 rows)",
            "Executes one read-only Cypher query against the Relate snapshot. Write clauses (CREATE, MERGE, SET, DELETE, REMOVE, DROP, CALL, LOAD, COPY) are rejected before execution; at most 500 rows are returned.",
            ReadOnlyHint: true,
            DestructiveHint: false,
            IdempotentHint: true,
            new Dictionary<string, object?>
            {
                ["type"] = "object",
                ["properties"] = new Dictionary<string, object?>
                {
                    ["query"] = new Dictionary<string, object?> { ["type"] = "string", ["description"] = "Read-only Cypher MATCH/RETURN query." },
                    ["params"] = new Dictionary<string, object?> { ["type"] = "object", ["description"] = "Optional named Cypher query parameters." },
                },
                ["required"] = new[] { "query" },
                ["additionalProperties"] = false,
            }),
        new(
            "anamnesis_plan",
            "Data-driven anamnesis plan",
            "What stands out in your values, what the graph already settles, and questions left",
            "Builds the personalized anamnesis plan from lab values, wearables, and prior answers: findings, already-known facts, skipped/answered items, and open questions.",
            ReadOnlyHint: true,
            DestructiveHint: false,
            IdempotentHint: true,
            new Dictionary<string, object?>
            {
                ["type"] = "object",
                ["properties"] = new Dictionary<string, object?>
                {
                    ["language"] = new Dictionary<string, object?> { ["type"] = "string", ["enum"] = new[] { "en", "de" }, ["description"] = "Response language ('en' or 'de')." },
                },
                ["additionalProperties"] = false,
            }),
        new(
            "save_anamnesis_answers",
            "Save anamnesis answers",
            "Validate and queue data-driven anamnesis answers for the app to store",
            "Validates answers against Klarbefund's data-driven anamnesis questionnaire and queues them in Inbox/ for the main Klarbefund app to store in Relate.",
            ReadOnlyHint: false,
            DestructiveHint: false,
            IdempotentHint: false,
            new Dictionary<string, object?>
            {
                ["type"] = "object",
                ["properties"] = new Dictionary<string, object?>
                {
                    ["answers"] = new Dictionary<string, object?> { ["type"] = "object", ["description"] = "Map of anamnesis linkId (or dated key linkId@YYYY-MM-DD) to code or {codes, text}." },
                    ["source"] = new Dictionary<string, object?> { ["type"] = "string", ["description"] = "Optional client name (defaults to 'claude')." },
                },
                ["required"] = new[] { "answers" },
                ["additionalProperties"] = false,
            }),
        new(
            "doctor_letter",
            "Doctor's letter",
            "GP or specialist doctor's letter as Markdown (Short or Full, DE/EN)",
            "Generates the structured doctor's letter from the read-only snapshot as Markdown — GP overview or specialist view, brief (1-page triage) or full (printed labs, dated guideline trends, 12w wearables, anamnesis, questions).",
            ReadOnlyHint: true,
            DestructiveHint: false,
            IdempotentHint: true,
            new Dictionary<string, object?>
            {
                ["type"] = "object",
                ["properties"] = new Dictionary<string, object?>
                {
                    ["variant"] = new Dictionary<string, object?> { ["type"] = "string", ["enum"] = new[] { "gp", "specialist" }, ["description"] = "gp (overview) or specialist (one risk)." },
                    ["risk"] = new Dictionary<string, object?> { ["type"] = "string", ["enum"] = new[] { "cardiovascular", "diabetes", "kidney", "liver", "fitness", "bone" }, ["description"] = "Required when variant is specialist." },
                    ["detail"] = new Dictionary<string, object?> { ["type"] = "string", ["enum"] = new[] { "brief", "full" }, ["description"] = "brief (default) or full." },
                    ["language"] = new Dictionary<string, object?> { ["type"] = "string", ["enum"] = new[] { "en", "de" }, ["description"] = "Output language: en or de." },
                },
                ["additionalProperties"] = false,
            }),
        new(
            "anamnesis_protocols",
            "Clinical anamnesis protocols",
            "Validated questionnaires (LE8, FINDRISC, AUDIT-C, MEDAS-14, PHQ-2…), prefills, and assessments",
            "Returns the catalog of validated clinical protocols, graph prefill state, stored protocol responses, and saved assessments.",
            ReadOnlyHint: true,
            DestructiveHint: false,
            IdempotentHint: true,
            new Dictionary<string, object?>
            {
                ["type"] = "object",
                ["properties"] = new Dictionary<string, object?>
                {
                    ["language"] = new Dictionary<string, object?> { ["type"] = "string", ["enum"] = new[] { "en", "de" }, ["description"] = "Protocol display language." },
                },
                ["additionalProperties"] = false,
            }),
        new(
            "save_protocol_answers",
            "Save protocol answers",
            "Validate one clinical questionnaire and queue it for scoring & SNOMED CT coding",
            "Validates answers for one clinical protocol (e.g. le8, findrisc, audit-c, medas-14, phq-2, tobacco, family-cvd, lipid-medication, diet, plant-based) and hands them to the app via Inbox/ for scoring and SNOMED CT coding.",
            ReadOnlyHint: false,
            DestructiveHint: false,
            IdempotentHint: false,
            new Dictionary<string, object?>
            {
                ["type"] = "object",
                ["properties"] = new Dictionary<string, object?>
                {
                    ["protocol"] = new Dictionary<string, object?> { ["type"] = "string", ["description"] = "Protocol ID (e.g. 'le8', 'findrisc', 'audit-c')." },
                    ["answers"] = new Dictionary<string, object?> { ["type"] = "object", ["description"] = "Map of linkId to option code or array/object." },
                    ["source"] = new Dictionary<string, object?> { ["type"] = "string", ["description"] = "Optional client name (defaults to 'claude')." },
                },
                ["required"] = new[] { "protocol", "answers" },
                ["additionalProperties"] = false,
            }),
        new(
            "save_assessment",
            "Save structured assessment",
            "Store confirmed clinical findings linked to observations, risks, and protocols",
            "Validates a structured reading assessment (kinds: risk, treated, data-quality, discrepancy, habit, ask-doctor, test; severities: info, watch, high) and queues it in Inbox/ so the app stores findings linked to Observations, HealthRisks, and QuestionnaireResponses.",
            ReadOnlyHint: false,
            DestructiveHint: false,
            IdempotentHint: false,
            new Dictionary<string, object?>
            {
                ["type"] = "object",
                ["properties"] = new Dictionary<string, object?>
                {
                    ["title"] = new Dictionary<string, object?> { ["type"] = "string" },
                    ["summary"] = new Dictionary<string, object?> { ["type"] = "string" },
                    ["protocols"] = new Dictionary<string, object?> { ["type"] = "array", ["items"] = new Dictionary<string, object?> { ["type"] = "string" } },
                    ["findings"] = new Dictionary<string, object?> { ["type"] = "array", ["description"] = "List of finding objects with kind, severity, title, text, observations, risks." },
                    ["source"] = new Dictionary<string, object?> { ["type"] = "string" },
                },
                ["required"] = new[] { "title", "findings" },
                ["additionalProperties"] = false,
            }),
    ];

    public static IReadOnlyList<string> PromptGroups { get; } =
    [
        "Overview & data quality",
        "Lipids, heart & vessels",
        "Metabolism, organs & bone",
        "Guidelines & evidence",
        "Wearables & activity",
        "Anamnesis & preparation",
    ];

    public static IReadOnlyList<McpPromptSpec> Prompts { get; } =
    [
        // 1. Overview & data quality (5)
        new("overview-whats-in-graph", PromptGroups[0], "What is in my health graph?", "Inventory node counts, sources, and date span.",
            [], "Call get_schema and summarize what is in this health graph: distinct lab reports, non-duplicate observations, wearable series, anamnesis responses, and stored assessments, with earliest and latest dates."),
        new("overview-lab-reports", PromptGroups[0], "List my lab reports", "Chronological table of imported diagnostic reports.",
            [], "Query DiagnosticReport and DocumentReference nodes with performers, dates, and observation counts (distinguishing primary observations vs duplicates)."),
        new("overview-data-quality", PromptGroups[0], "Check data quality & unmapped values", "Find unmapped values, comparator bounds, and missing units.",
            [], "Query Observations without LOINC codes (e.g. NCBI taxa or unmappedReason) and Observations with comparators like < or >. Do not invent codes or units."),
        new("overview-duplicates", PromptGroups[0], "Find duplicate values across reports", "Inspect SAME_AS links and duplicateOf flags.",
            [], "Query Observation-[:SAME_AS]->Observation links to show which lab values appeared in multiple reports and which copy was kept as primary."),
        new("overview-scores-and-evidence", PromptGroups[0], "Show stored risk scores & inputs", "Review ScoreResult nodes and the exact Observations they read.",
            [], "Query ScoreResult-[:OF]->RiskScore-[:ESTIMATES]->HealthRisk and optional FROM->Observation inputs, quoting source citations and observation dates verbatim."),

        // 2. Lipids, heart & vessels (5)
        new("lipids-ldl-trend", PromptGroups[1], "LDL cholesterol trend", "Chronological LDL values, units, source kind, and guideline targets.",
            [], "Inspect LOINC 2089-1 / 13457-7 / 22748-8 / 18262-6 with o.duplicateOf IS NULL, matching ReferenceRange nodes and stating printed reference range + OCR/digital provenance."),
        new("lipids-beyond-ldl", PromptGroups[1], "Lipids beyond LDL", "Compare LDL, Non-HDL, ApoB, triglycerides, HDL, and remnant cholesterol.",
            [], "Retrieve latest same-day lipid panel markers (TC, LDL, HDL, TG, ApoB, Non-HDL) without guessing missing conversions, plus their guideline/optimal ReferenceRanges."),
        new("lipids-apob-and-remnant", PromptGroups[1], "ApoB and atherogenic particles", "Inspect ApoB alongside triglycerides and HDL.",
            [], "Query ApoB (1884-6), triglycerides, HDL, and linked cardiovascular Knowledge studies."),
        new("lipids-lpa", PromptGroups[1], "Lipoprotein(a) status", "Inspect Lp(a) value and EAS/DEGAM perspectives.",
            [], "Query LOINC 10835-7 and the guideline questions / disagreements concerning routine vs single adult Lp(a) measurement."),
        new("lipids-statin-context", PromptGroups[1], "Lipid values with medication context", "Cross-check lipid trends against lipid-lowering answers.",
            [], "Compare LDL/ApoB trends against stored anamnesis answers on lipid-medication and statin intolerance evidence nodes."),

        // 3. Metabolism, organs & bone (5)
        new("metabolic-glucose-and-hba1c", PromptGroups[2], "Blood sugar & HbA1c", "Trend of HbA1c and fasting glucose against diabetes ranges.",
            [], "Query LOINC 4548-4 and 1558-6 / 2345-7 (o.duplicateOf IS NULL) plus ReferenceRange nodes and FINDRISC status."),
        new("metabolic-liver-fib4", PromptGroups[2], "Liver markers & FIB-4 context", "Inspect AST, ALT, GGT, platelets, and alcohol/anamnesis context.",
            [], "Query AST (1920-8), ALT (1742-6), GGT (2324-2), platelets (777-3), and check whether same-visit pairs support FIB-4."),
        new("metabolic-kidney-egfr-creatinine", PromptGroups[2], "Kidney function, creatinine & creatine", "Check creatinine, eGFR, uACR, and creatine/protein supplement answers.",
            [], "Query 2160-0, eGFR codes, uACR codes, and the creatine-protein anamnesis answer so elevated creatinine is interpreted with supplement context."),
        new("metabolic-vitamin-d", PromptGroups[2], "Vitamin D and bone mineral status", "Inspect 25-OH vitamin D trends, units (ng/mL vs nmol/L), and supplements.",
            [], "Query 62292-8 / 68438-1 / 1989-3 carefully respecting ng/mL vs nmol/L (2.496 factor) alongside the supplements anamnesis answer."),
        new("metabolic-iron-and-thyroid", PromptGroups[2], "Ferritin & TSH overview", "Review iron stores and thyroid stimulating hormone with lab ranges.",
            [], "Query Ferritin (2276-4) and TSH (3016-3) across reports with exact printed lab reference intervals and dates."),

        // 4. Guidelines & evidence (4)
        new("guidelines-for-me", PromptGroups[3], "Which guideline questions apply to me?", "Check age, answers, and measured tests against German guidelines.",
            [], "Query ClinicalQuestion nodes alongside Patient demographics, Answer nodes, and GuidelineRecommendation facts without fabricating guideline text."),
        new("guidelines-after-cutoff", PromptGroups[3], "New studies after guideline adoption", "Review AFTER_CUTOFF_OF study nodes and quality gates.",
            [], "Query Study-[:AFTER_CUTOFF_OF]->Study (guideline) edges including gatePassed and gateReasons so newer trials are framed accurately next to active guidelines."),
        new("guidelines-disagreements", PromptGroups[3], "Where guidelines disagree", "Inspect DISAGREES_WITH edges and dissenters.",
            [], "Query Study-[:DISAGREES_WITH]->Study and show both positions neutrally as questions for the person's doctor."),
        new("guidelines-study-appraisal", PromptGroups[3], "Appraise a specific topic", "Inspect Study design, registry status, funding, and certainty.",
            [new("topic", "Clinical topic or marker name (e.g. LDL targets, Lp(a), statin side effects)", Required: false)],
            "Query Study nodes filtered by {topic} (if given) showing studyType, ClinicalTrials.gov phase/registration, gateStatus, and conflict-of-interest ratings."),

        // 5. Wearables & activity (3)
        new("wearables-rhr-and-hrv", PromptGroups[4], "Resting heart rate & HRV trend", "Compare recent 12 weeks against prior 52 weeks.",
            [], "Query device-weekly-mean Observations for LOINC 40443-4 and 80404-7 and summarize recent 12-week averages versus prior year."),
        new("wearables-fitness-and-sleep", PromptGroups[4], "Steps, exercise minutes, VO2 max & sleep", "Summarize activity and sleep duration weekly means.",
            [], "Query device-weekly-mean Observations for 41950-7, 55411-3, 94122-9, 93832-4 and compare with LE8 answers."),
        new("wearables-labs-correlation", PromptGroups[4], "Line up wearables with lab dates", "Inspect resting HR, HRV, weight, and lab check dates side by side.",
            [], "Query device-weekly-mean Observations around DiagnosticReport dates to show whether weight/resting HR trends align chronologically with lab changes."),

        // 6. Anamnesis & preparation (6)
        new("anamnesis-start", PromptGroups[5], "Start data-driven anamnesis", "Ask only the questions left open by your data.",
            [new("language", "en or de", Required: false)],
            "Call anamnesis_plan(language='{language}') and ask the user concisely through the open questions one group at a time; confirm before calling save_anamnesis_answers."),
        new("anamnesis-protocol", PromptGroups[5], "Run one validated protocol", "Walk through LE8, FINDRISC, AUDIT-C, MEDAS-14, PHQ-2, etc.",
            [new("protocol", "Protocol ID such as le8, findrisc, audit-c, medas-14, phq-2, tobacco, family-cvd, lipid-medication", Required: true)],
            "Call anamnesis_protocols, show what is already prefilled for protocol '{protocol}', ask only the missing items, and confirm before save_protocol_answers."),
        new("anamnesis-doctor-letter-gp", PromptGroups[5], "Prepare GP doctor's letter", "Generate and summarize the GP visit letter.",
            [new("language", "en or de", Required: false), new("detail", "brief or full", Required: false)],
            "Call doctor_letter(variant='gp', detail='{detail}', language='{language}') and highlight the priority items and questions to take to the appointment."),
        new("anamnesis-doctor-letter-specialist", PromptGroups[5], "Prepare specialist doctor's letter", "Generate a risk-focused letter with connected risks.",
            [new("risk", "cardiovascular, diabetes, kidney, liver, fitness, or bone", Required: true), new("language", "en or de", Required: false)],
            "Call doctor_letter(variant='specialist', risk='{risk}', detail='brief', language='{language}') and summarize the risk connections and marker course."),
        new("anamnesis-save-assessment", PromptGroups[5], "Record a reading assessment", "Summarize findings with observation links after explicit confirmation.",
            [], "Synthesize the current labs, wearables, and anamnesis into clear non-diagnostic findings (risk, treated, data-quality, discrepancy, habit, ask-doctor, test), ask the user to confirm, then call save_assessment."),
        new("anamnesis-compare-assessments", PromptGroups[5], "Review saved assessments", "Compare past saved assessments against newer reports.",
            [], "Call anamnesis_protocols to read stored assessments and check via read_cypher whether newer Observations or Answers change any earlier finding."),
    ];

    public static IReadOnlyList<McpGuideSpec> Guides { get; } =
    [
        new(
            "klarbefund://guide/schema",
            "schema",
            "Graph Schema & Labels",
            "Node labels, relationship types, FHIR/OMOP layers, and de-duplication.",
            "text/markdown",
            """
            # Klarbefund Graph Schema

            - **L3 FHIR**: `Patient`, `DiagnosticReport`, `DocumentReference`, `Observation`, `Provenance`, `Organization`.
            - **L4 OMOP CDM**: `OMOPPerson`, `OMOPMeasurement` (`MAPPED_TO`, `HAS_MEASUREMENT`).
            - **L5 Ontologies**: `LoincCode` (`CODED_BY`), `NcbiTaxon` (`IDENTIFIES`), `SnomedCode` (`CODED_BY`).
            - **De-duplication**: Observations printed in multiple reports link via `(:Observation)-[:SAME_AS]->(:Observation)`. Always filter `o.duplicateOf IS NULL`.
            """),
        new(
            "klarbefund://guide/values-and-units",
            "values-and-units",
            "Values, Units & Comparators",
            "Exact unit conversion boundaries and `<` / `>` comparator rules.",
            "text/markdown",
            """
            # Values, Units & Comparators

            - Never convert units by guesswork or compare raw `valueQuantity` across mixed units (`mg/dL` vs `mmol/L`, `ng/mL` vs `nmol/L`).
            - Known exact factors in Klarbefund: Cholesterol/LDL/HDL/Non-HDL `38.67`, Triglycerides `88.57`, Glucose `18.016`, Creatinine `88.42`, Vitamin D `2.496`, `ukat/L -> u/L` `* 60`, `g/L -> mg/dL` `* 100`.
            - Comparators (`<`, `>`) on `Observation.comparator` limit what can be concluded against a range interval.
            """),
        new(
            "klarbefund://guide/knowledge",
            "knowledge",
            "Knowledge Layer (Risks & Ranges)",
            "HealthRisk, RiskScore, ReferenceRange, and Study nodes.",
            "text/markdown",
            """
            # Knowledge Layer

            - `LoincCode-[:MARKER_OF]->HealthRisk` ties biomarkers to risks (`cardiovascular`, `diabetes`, `kidney`, `liver`, `fitness`, `bone`).
            - `HealthRisk-[:RAISES_RISK_OF]->HealthRisk` records meta-analytic risk relationships.
            - `ReferenceRange-[:APPLIES_TO]->LoincCode` includes both official guideline limits (`guidelineLow`/`High`) and optimal bands (`optimalLow`/`High`) with `validFrom`/`validUntil`.
            """),
        new(
            "klarbefund://guide/guidelines",
            "guidelines",
            "German Guidelines & Appraisals",
            "Copyright-safe guideline metadata, dissent, and quality gates.",
            "text/markdown",
            """
            # Guidelines & Study Appraisals

            - Klarbefund stores metadata, box numbers, recommendation grades (`⇑⇑`, `⇑`, `⇔`, `⇓`, `⇓⇓`), page references, and LOINC mappings — **no verbatim copyright guideline prose**.
            - `AFTER_CUTOFF_OF` links newer studies to active guidelines alongside quality gate status (`gatePassed`, `gateReasons`).
            """),
        new(
            "klarbefund://guide/anamnesis",
            "anamnesis",
            "Data-Driven Anamnesis & Protocols",
            "Clinical protocols, prefilling from Relate, and SNOMED CT coding.",
            "text/markdown",
            """
            # Anamnesis & Protocols

            - `anamnesis_plan` computes findings from your labs/wearables and skips questions already settled by prior answers or data.
            - Validated protocols (`le8`, `findrisc`, `audit-c`, `medas-14`, `phq-2`, `tobacco`, `family-cvd`, `lipid-medication`, `diet`, `plant-based`) are scored and coded with SNOMED CT by Klarbefund for Windows when applied from `Inbox/`.
            """),
        new(
            "klarbefund://guide/assessment",
            "assessment",
            "Clinical Assessments & Confirmation",
            "Structured non-diagnostic findings stored with evidence links.",
            "text/markdown",
            """
            # Assessments

            - Allowed finding kinds: `risk`, `treated`, `data-quality`, `discrepancy`, `habit`, `ask-doctor`, `test`.
            - Severities: `info`, `watch`, `high`.
            - Every finding may cite exact `Observation.resourceId` values (`ABOUT`) and `HealthRisk.id` values (`CONCERNS`).
            - Always confirm the full JSON with the user before calling `save_assessment`.
            """),
        new(
            "klarbefund://guide/security",
            "security",
            "Security & Privacy Model on Windows",
            "Read-only snapshot, Inbox hand-off, AES-256-GCM sealing, and stdio boundary.",
            "text/markdown",
            """
            # Security & Privacy Model (Windows)

            - **Rest state**: `health.rl.sealed` is AES-256-GCM encrypted using a hardware TPM inside CurrentUser DPAPI (`KBT2`) or CurrentUser DPAPI alone (`KBD1`) protected 256-bit key.
            - **Live unlock**: Requires Windows Hello (when configured) and active Windows user session; auto-seals on Lock (`SessionSwitch`), Sleep (`PowerModeChanged`), or exit.
            - **MCP isolation**: `klarbefund-mcp.exe` runs locally over **stdio only** (no HTTP listener, hence OAuth 2.1 is not applicable), opens ONLY the temporary `Snapshot/health.rl` read-only (`open` heartbeat < 20s), blocks Cypher write keywords, caps results at 500 rows, and writes validated answers exclusively into `Inbox/` for the main app to ingest.
            """),
        new(
            "klarbefund://guide/examples",
            "examples",
            "Cypher Examples & Prompt Recipes",
            "Tested read-only Cypher patterns for this schema.",
            "text/markdown",
            """
            # Example Read-Only Cypher Queries

            ```cypher
            // Latest non-duplicate lab values with report info
            MATCH (:Patient)-[:HAS_DIAGNOSTIC_REPORT]->(r:DiagnosticReport)-[:HAS_RESULT]->(o:Observation)
            WHERE o.duplicateOf IS NULL
            RETURN left(o.effectiveDate, 10) AS date, o.display AS name, o.valueQuantity AS val, o.unit AS unit, r.performer AS lab
            ORDER BY date DESC LIMIT 50
            ```
            """),
    ];

    public static string RenderPrompt(McpPromptSpec prompt, IReadOnlyDictionary<string, string>? args)
    {
        var text = prompt.Template;
        foreach (var arg in prompt.Arguments)
        {
            var val = args is not null && args.TryGetValue(arg.Name, out var supplied) && !string.IsNullOrWhiteSpace(supplied)
                ? supplied.Trim()
                : (arg.Name == "language" ? "en" : (arg.Name == "detail" ? "brief" : string.Empty));
            text = text.Replace("{" + arg.Name + "}", val, StringComparison.Ordinal);
        }

        var sb = new StringBuilder(text.Trim());
        sb.AppendLine();
        sb.AppendLine();
        sb.AppendLine(GroundingRules.Trim());
        return sb.ToString();
    }

    public static string UseCasesMarkdown { get; } = BuildUseCasesMarkdown();

    private static string BuildUseCasesMarkdown()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# What AI can do with Klarbefund on Windows");
        sb.AppendLine();
        sb.AppendLine("- **Transport:** Local `stdio` JSON-RPC (`klarbefund-mcp.exe`). No local HTTP server or open TCP port for MCP, so browser OAuth redirects do not apply.");
        sb.AppendLine("- **Database isolation:** Reads only the live read-only snapshot (`%LocalAppData%\\Klarbefund\\HealthGraph\\Snapshot\\health.rl`) while Klarbefund is unlocked (`Snapshot\\open` heartbeat < 20s). Write queries are rejected.");
        sb.AppendLine("- **Confirmed writes:** `save_anamnesis_answers`, `save_protocol_answers`, and `save_assessment` write validated JSON envelopes to `Inbox/` for Klarbefund to commit.");
        sb.AppendLine();
        sb.AppendLine($"## {Tools.Count} Tools");
        foreach (var t in Tools)
            sb.AppendLine($"- **`{t.Name}`** ({(t.ReadOnlyHint ? "read-only" : "queues via Inbox")}) — {t.Summary}");
        sb.AppendLine();
        sb.AppendLine($"## {Prompts.Count} Prompts");
        foreach (var g in PromptGroups)
        {
            sb.AppendLine($"### {g}");
            foreach (var p in Prompts.Where(x => x.Group == g))
                sb.AppendLine($"- **`{p.Name}`**: {p.Title}");
        }
        return sb.ToString();
    }
}
