# The Klarbefund MCP server

Klarbefund for Mac brings its own [Model Context Protocol](https://modelcontextprotocol.io) server, `klarbefund-mcp`, a small sandboxed helper inside the app (`Klarbefund.app/Contents/Helpers/klarbefund-mcp`). Claude Desktop starts it when you connect Claude in step 3 of the app; through it Claude reads your health graph, read-only, while Klarbefund for Mac is open. It is the server behind the "Klarbefund Health Graph" extension. For the app itself see [MAC.md](MAC.md).

What it offers:

- **8 tools**: `get_schema` (labels and relationship types with counts), `read_cypher` (one `MATCH ... RETURN` query, at most 500 rows), `anamnesis_plan` (what stands out in your own values, what your data already answers, and only the questions left), `doctor_letter` (your doctor's letter for the GP or a specialist as Markdown, German or English: the latest lab tests as printed, trends, Apple Watch vitals, sport, anamnesis and questions; the same letter Klarbefund for Mac prints) and `anamnesis_protocols` (the validated questionnaires, your earlier answers and assessments), all read-only; and three that hand what you confirmed to Klarbefund for Mac to store: `save_anamnesis_answers`, `save_protocol_answers` (one questionnaire, scored, coded with SNOMED CT) and `save_assessment` (the findings of a reading, linked to their values). See [The anamnesis skill](#the-anamnesis-skill) and [The Klarbefund skill and assessments](#the-klarbefund-skill-and-assessments).
- **28 prompts**, the use cases you pick from Claude's **+** menu: risks and what to improve, values and trends, the doctor's visit, habits and Apple Watch (with the validated protocols and the personal anamnesis), the graph and the evidence (with a check of a publication for contradictions and spin), setup and privacy. Each prompt carries Klarbefund's rules: dates and the age of every value, newer evidence before older, ask about habits the graph cannot know, not medical advice.
- **8 guides** as MCP resources (`klarbefund://guide/...`, Markdown) that Claude can read: start, install, pairing, usage, the graph and the 3D view, how evidence is weighed, security, and the list of prompts.
- **Instructions** that describe the graph's schema and the same rules, sent when a client connects.

The extension's version is the app's version and build (1.0.9 for build 9), so Claude Desktop tells builds apart; it runs its own copy of the helper, so a new build's tools reach Claude when the extension is installed again (see [MAC.md](MAC.md), Updating).

Prompts, guides and rules live in one file, [`apps/mac/Shared/MCPCatalog.swift`](../apps/mac/Shared/MCPCatalog.swift). The helper serves it, the app's "What Claude can do here" sheet shows it, and the Claude Desktop extension's manifest lists it. No health data is in it: these are texts, the same for everyone.

## Transport and protocol revisions

The server speaks MCP over **stdio**: JSON-RPC 2.0, one message per line on standard input and output. It is a child process of Claude Desktop and opens no port.

| Revision | How a client starts | Notes |
| --- | --- | --- |
| `2026-07-28` | `server/discover`, then every request names the revision in `params._meta["io.modelcontextprotocol/protocolVersion"]` | Stateless. Results carry `resultType: "complete"` and the server in `_meta["io.modelcontextprotocol/serverInfo"]`; lists and guides carry `ttlMs: 3600000` and `cacheScope: "public"` (they change only with an app update). Tool results are never marked cacheable. An unknown revision is answered with `-32022 Unsupported protocol version` and `data: {supported, requested}`. |
| `2025-11-25`, `2025-06-18`, `2025-03-26`, `2024-11-05` | `initialize` | The server answers with the client's revision if it knows it, else `2025-11-25`. A request without the `_meta` revision is treated as one of these. |

Over stdio a 2026-07-28 client probes with `server/discover` first and falls back to `initialize` when that fails, so old and new clients both connect. The capabilities are `tools`, `prompts` and `resources`, each with `listChanged: false`.

## Security

What protects the data, from the inside out:

- **The graph at rest.** One Neo4j Relate file (`health.rl`) inside Klarbefund for Mac's sandbox. While the app is closed it exists only as `health.rl.sealed`, AES-256-GCM, with a key that stays in this Mac's keychain (this device only).
- **A snapshot only while the app is open.** The app writes a copy to `Snapshot/health.rl` in its app-group container after each transfer and deletes it when it quits. Without the snapshot the server answers every query with "Klarbefund for Mac is not open, so the health graph is sealed".
- **No network.** The helper is sandboxed with exactly two entitlements, `com.apple.security.app-sandbox` and `com.apple.security.application-groups` (the app group it shares with the app). Without `com.apple.security.network.client` or `network.server` it can neither open a port nor reach the network; macOS enforces that, not the code. (The app itself has the network entitlements, for receiving from the iPhone over the local Wi-Fi.)
- **Read-only, twice; answers only through the app.** The helper opens the snapshot read-only (`HealthStore(path:readOnly: true)`), and before that it refuses any query containing a write clause (`CREATE`, `MERGE`, `DELETE`, `DETACH`, `SET`, `REMOVE`, `DROP`, `LOAD CSV`, `FOREACH`). The snapshot is a copy: even a write that got through would not reach the sealed graph. The one way anything is written is `save_anamnesis_answers`: the helper checks the answers against the questions and leaves one request file in the app-group container's `Inbox`; Klarbefund for Mac, which owns the graph, stores it and deletes the file (also when it refuses it; its activity list says why). The helper serves the snapshot only while the app's heartbeat (`Snapshot/open`, touched every 3 seconds) is fresh, and removes a snapshot a crash left behind. Nothing but anamnesis answers can be written that way.
- **You approve.** The reading tools are annotated `readOnlyHint: true`, `destructiveHint: false`, `openWorldHint: false`; `save_anamnesis_answers` `readOnlyHint: false`, `destructiveHint: false`. Claude Desktop asks before a tool runs unless you allowed it, and the prompt asks you to confirm your answers before they are saved.
- **What reaches the conversation.** The rows Claude asks for go into your Claude conversation, like anything you type, under your Claude account's privacy settings. Ask for counts and summaries when you do not need the values. Prompts, guides and the lists contain no health data.

### Why there is no OAuth

MCP's authorization is OAuth 2.1, and it is defined for HTTP transports. For stdio the [specification](https://modelcontextprotocol.io/specification/2025-11-25/basic/authorization) is explicit:

> Implementations using an STDIO transport SHOULD NOT follow this specification, and instead retrieve credentials from the environment.

This server takes no credentials at all: there is no remote party to authenticate. The operating system decides who can start it (the logged-in user, through Claude Desktop) and which files it can read (its sandbox and the app group).

### What a remote version would need

If Klarbefund ever offered the graph to claude.ai or another device, the server would have to run over **Streamable HTTP** and follow MCP's authorization:

- **OAuth 2.1** with an authorization server of its own; the MCP server is an OAuth resource server that accepts only access tokens issued for it.
- **PKCE** (S256) on every authorization code flow.
- **Protected Resource Metadata, [RFC 9728](https://www.rfc-editor.org/rfc/rfc9728)**: the server publishes which authorization server it trusts and points to it in its `WWW-Authenticate` challenge.
- **Resource Indicators, [RFC 8707](https://www.rfc-editor.org/rfc/rfc8707)**: clients name the server in the `resource` parameter, so tokens are bound to it; the server checks the audience and never passes a token on.
- **Issuer validation, [RFC 9207](https://www.rfc-editor.org/rfc/rfc9207)**: clients check the `iss` parameter of the authorization response against the authorization server they started with, against mix-up attacks.
- HTTPS, `Origin` checks, and a data store that is no longer only on the Mac, which is a different privacy promise from the one Klarbefund makes today.

## Inspect it yourself

With the official [MCP Inspector](https://github.com/modelcontextprotocol/inspector). Build the app first (`cd apps/mac && xcodegen generate && xcodebuild -scheme Klarbefund build`), then point the Inspector at the helper:

```bash
HELPER=$(ls -t ~/Library/Developer/Xcode/DerivedData/Klarbefund-*/Build/Products/Debug/Klarbefund.app/Contents/Helpers/klarbefund-mcp | head -1)

# CLI: one method per run, JSON out
npx -y @modelcontextprotocol/inspector@2.13.0 --cli --format json $HELPER --method tools/list
npx -y @modelcontextprotocol/inspector@2.13.0 --cli --format json $HELPER --method prompts/list
npx -y @modelcontextprotocol/inspector@2.13.0 --cli --format json $HELPER --method resources/list
npx -y @modelcontextprotocol/inspector@2.13.0 --cli --format json $HELPER --method resources/read --uri klarbefund://guide/security
npx -y @modelcontextprotocol/inspector@2.13.0 --cli --format json $HELPER --method prompts/get --prompt-name marker_trend --prompt-args marker=LDL
# the same over 2026-07-28 instead of initialize
npx -y @modelcontextprotocol/inspector@2.13.0 --cli --format json --protocol-era modern $HELPER --method prompts/list

# Web UI: starts on localhost and opens the browser; add a stdio server whose command is $HELPER
npx -y @modelcontextprotocol/inspector@2.13.0
```

Or by hand, one JSON line in, one out:

```bash
echo '{"jsonrpc":"2.0","id":1,"method":"server/discover","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28"}}}' | $HELPER
```

`tools/call` with `get_schema` or `read_cypher` reads your real graph while Klarbefund for Mac is open: the rows go to your terminal or the Inspector, not to Claude.

`scripts/mcp_capabilities.sh` runs the Inspector CLI (pinned to 2.13.0) against the newest build and rewrites the section below; `--check` only checks it is current. It calls list and discovery methods only.

## What the server offers

<!-- generated:start -->
Generated by `scripts/mcp_capabilities.sh` with the MCP Inspector 2.13.0 (`--cli`) against the built `klarbefund-mcp`: the lists below are what a client receives. Do not edit by hand.

- **Server:** klarbefund-health
- **Revisions** (`server/discover`): `2026-07-28`, `2025-11-25`, `2025-06-18`, `2025-03-26`, `2024-11-05`
- **Capabilities:** prompts, resources, tools
- **Counts:** 8 tools, 28 prompts, 8 resources (the same prompt list through `initialize` and through 2026-07-28)

### Tools

| Tool | Title | Annotations | Description |
| --- | --- | --- | --- |
| `get_schema` | Health graph schema | readOnlyHint: true, destructiveHint: false, openWorldHint: false | Labels and relationship types in the user's health graph, with counts. Call this first. |
| `read_cypher` | Read-only Cypher query | readOnlyHint: true, destructiveHint: false, openWorldHint: false | Run one read-only Cypher query (MATCH ... RETURN) against the user's health graph. Returns JSON rows (at most 500). |
| `anamnesis_plan` | Anamnesis from my data | readOnlyHint: true, destructiveHint: false, openWorldHint: false | Findings in the user's own data (newest values outside the guideline range valid on their date, or at a limit; FIB-4; exercise test; blood oxygen; a score input only the user knows), what the graph already answers (known, and questions answered in the last 12 months under skipped), values too old to judge (rechecks), and only the questions left, each with its options, the findings that raise it and the LOINC codes it is about. Each finding lists tests to ask the doctor for (for example cystatin C, a coronary calcium score, Lp(a) for relatives), each only while the graph has no value for it. Ask these questions; do not ask what known or skipped already answers. |
| `doctor_letter` | Doctor's letter | readOnlyHint: true, destructiveHint: false, openWorldHint: false | The user's doctor's letter as Markdown, the same one Klarbefund for Mac prints. detail brief (default): one page for a short visit, red topics (the newest value of a risk marker outside a guideline target, at most four) and yellow ones (outside only a population or the lab's range, at most three), their course, the questions, the risk factors from the anamnesis and the questionnaires' sources. detail full: the latest lab tests exactly as printed (value, unit, the lab's range, report, lab, the printed line), every marker's dated values compared only with a guideline range in the same unit valid on the value's date (source named), Apple Watch weekly means (the recent 12 weeks against the year before), sport and activity, the latest anamnesis answer per question in the user's own words, and plain questions for the doctor. A value seen in two reports counts once. variant: gp (an overview of everything) or specialist (one health risk, with risk: cardiovascular, diabetes, kidney, liver, fitness or bone; adds the risks it raises and is raised by). language: de or en. Quote its numbers as they stand; never a diagnosis. |
| `save_anamnesis_answers` | Store my anamnesis answers | readOnlyHint: false, destructiveHint: false, idempotentHint: false, openWorldHint: false | Hands the user's anamnesis answers to Klarbefund for Mac, which checks them and stores them in the health graph. Only after the user has seen and confirmed the answers. Keys are the question keys from anamnesis_plan (e.g. smoking, exercise-before-sample@2026-01-15); a value is an option code, a list of codes where several are allowed, or {"codes": [...], "text": "the user's own words", "basedOn": [LOINC codes from the plan], "findings": [finding ids from the plan]}. A code that is not one of the question's options refuses all answers. |
| `anamnesis_protocols` | Anamnesis protocols | readOnlyHint: true, destructiveHint: false, openWorldHint: false | The validated questionnaires in the graph's own category: Life's Essential 8, FINDRISC, AUDIT-C, MEDAS-14, PHQ-2, and structured history (tobacco as the Patient Summary codes it, family history read by the ESC 2021 rule, lipid-lowering medication with dates, eating pattern and fasting, and for a vegetarian or vegan diet the plant-based follow-up: the AHS-2 diet group and how B12, iodine, omega-3 and calcium are covered). Each question with its LOINC code, options with points and the SNOMED CT concept each asserts, what in the graph can prefill it, the bands, why it matters and a critical note; plus what the user stored before. |
| `save_protocol_answers` | Store my answers to a protocol | readOnlyHint: false, destructiveHint: false, idempotentHint: false, openWorldHint: false | Hands one protocol's answers to Klarbefund for Mac, which checks, scores and stores them with their SNOMED CT codes. Only after the user has seen and confirmed them, prefilled ones included. protocol: an id from anamnesis_protocols (e.g. findrisc). answers: {linkId: option code, a list of codes where several are allowed, or {"codes": [...], "text": "YYYY-MM for a month, or the user's words", "prefilled": "where a prefilled answer came from"}}. A code that is not an option refuses all answers. |
| `save_assessment` | Store what this reading concluded | readOnlyHint: false, destructiveHint: false, idempotentHint: false, openWorldHint: false | Hands an assessment to Klarbefund for Mac, which stores it in the health graph: what you concluded from the values and answers, each finding linked to the values (Observation resourceId from read_cypher), the health risks (ids: cardiovascular, diabetes, kidney, liver, bone, fitness) and the protocols it rests on. Only after the user has seen and confirmed the findings. Never a diagnosis: say what the data shows and what to ask. kind: risk (what it means for a risk), treated (measured under a medicine or diet), data-quality (looks misread: check the paper), discrepancy (data and answer disagree), habit, ask-doctor, test. severity: info, watch, high. |

### Prompts

| Prompt | Title | Arguments | Description |
| --- | --- | --- | --- |
| `my_risks` | Where are my risks? | – | The six health risks the graph tracks, ranked by your recent values, with the main driver and the gaps. |
| `what_to_improve` | What should I improve first? | `focus` (optional) | The three changes with the largest expected benefit, with targets and when to measure again. |
| `tired_what_to_measure` | I always feel tired: what should I measure? | `since` (optional) | The lab values that can explain tiredness, which you have, and which are missing or old. |
| `heart_risk_score` | My 10-year heart risk (SCORE2) | – | SCORE2 from your graph and your smoking status, with the inputs, the category and what moves it. |
| `lipids_newer_markers` | My cholesterol, with the newer markers | – | LDL next to ApoB, non-HDL, the TG/HDL ratio, AIP, remnant cholesterol and Lp(a), over time. |
| `insulin_resistance` | Early signs of insulin resistance | – | HbA1c, fasting glucose, TyG, TG/HDL, liver values, waist and activity, before diabetes shows. |
| `kidney_check` | My kidneys over time | – | eGFR (CKD-EPI 2021) and its trend, the KDIGO category, and whether urine albumin is missing. |
| `liver_check` | My liver | – | ALT, AST, GGT, platelets and FIB-4 with the EASL cut-offs, and what alcohol and weight do. |
| `bone_check` | My bones and vitamin D | – | What the graph knows about bone health, and why one old vitamin D value says little. |
| `out_of_range` | Which values need attention? | – | Your newest values outside the guideline range, or inside it but not optimal, with sources. |
| `marker_trend` | How has a value changed? | `marker` | Every value of one marker over time, the range on each date, and the change per year. |
| `explain_value` | Explain one value | `marker` | What a marker measures, your values, its range and source, the risks it marks and what moves it. |
| `report_summary` | Summarise a lab report | `date` (optional) | One report in plain language: what was measured, what stands out, what changed since the last one. |
| `next_lab_panel` | What should my next lab test include? | – | The markers your graph lacks or has only old values of, ordered by what they would change. |
| `anamnesis` | Anamnesis from my data, for my family doctor | `language` (optional) | Questions only about what stands out in your own values, your answers stored in the graph, and a brief that helps your family doctor weigh your risks. |
| `anamnesis_protocols` | Validated anamnesis protocols, prefilled from my data | `protocol` (optional) | Life's Essential 8, FINDRISC, AUDIT-C, MEDAS-14 and more, filled in from your own values where they can be, the rest asked; scored, coded with SNOMED CT and stored in your graph. |
| `personal_anamnesis` | My personal anamnesis, from my risk profile | – | The whole reading: your main risk from your values, the protocols that matter for it (prefilled, the rest asked), the scores, and what it all means, stored in your graph. |
| `doctor_brief` | Write a doctor's brief | `reason` (optional), `language` (optional) | One page to hand over: reason, values outside the range, trends, scores, gaps, questions. |
| `doctor_visit` | Prepare my doctor's visit | – | The four most important topics for a short appointment, with trends, questions and sources. |
| `habits_interview` | Ask me about my habits | – | A short interview about what the graph cannot know, and how the answers change the picture. |
| `apple_watch` | My Apple Watch weeks | – | Resting heart rate, HRV, VO2 max, steps and sleep over time, and the risks they mark. |
| `whats_in_my_graph` | What is in my health graph? | – | The kinds of data, their sources and time span, and three good next questions. |
| `graph_guide` | Help me read my health graph | `question` (optional) | The layers of the graph, how they connect, three paths that matter for you, with the queries. |
| `old_evidence` | Which of my ranges rest on older evidence? | – | Ranges and claims from superseded or older sources, the newer view, and what changes for you. |
| `check_publication` | Check a publication for contradictions and spin | `paper` (DOI, PMID, registry ID or full text), `language` | What kind of study it is, registry against paper, abstract against results, numbers against numbers: every finding with its quote, never a verdict of fraud. |
| `research_copy` | What would a study see? | – | Your OMOP research copy: what a study under the EHDS would receive instead of your reports. |
| `setup_guide` | Install and connect Klarbefund | – | iPhone, Mac and Claude, step by step, with checks and troubleshooting. |
| `privacy_check` | What leaves my Mac? | – | Where your data is, what Claude can read, what reaches the conversation, and how it is protected. |

### Resources (guides)

| URI | Title | Type | Description |
| --- | --- | --- | --- |
| `klarbefund://guide/start` | Start here | text/markdown | What this server is, what it can read, and how to ask. |
| `klarbefund://guide/install` | Install Klarbefund and connect Claude | text/markdown | The apps, the order, the Connect button, and the manual setup. |
| `klarbefund://guide/pairing` | Pair your iPhone with your Mac | text/markdown | Export to my Mac (Relate): the QR code, the Wi-Fi, the pinned connection. |
| `klarbefund://guide/usage` | Ask good questions | text/markdown | The prompts, how to phrase your own questions, and useful queries. |
| `klarbefund://guide/graph` | The health graph and the 3D view | text/markdown | The layers of the graph, how they connect, and how to read the 3D view. |
| `klarbefund://guide/evidence` | How Klarbefund weighs evidence | text/markdown | Recency, guideline editions, older statements, and the newer markers. |
| `klarbefund://guide/security` | Security and privacy | text/markdown | Where the data is, what this server can do, the MCP transport, and why there is no OAuth. |
| `klarbefund://guide/use-cases` | What you can ask: the prompts | text/markdown | Every prompt this server offers, grouped, with what it does. |
<!-- generated:end -->

## The anamnesis skill

A questionnaire that asks everyone everything also asks what the graph already knows. The `anamnesis` prompt starts from your data instead:

1. **`anamnesis_plan` finds what stands out.** The newest value of each analyte (across its LOINC codes and units) against the guideline range that applied on its date, in the same unit and for your sex, else against the range the lab printed. A value outside it, or within 5 % of a limit, is a finding, and so is a value only the lab flags (Lp(a) inside the ESC/EAS range but above the lab's limit). Also: FIB-4 from 1.30 (AST, ALT and the platelet count of one visit, within 14 days), a peak systolic pressure in an exercise test from 210 mmHg (men) or 190 mmHg (women), Apple Watch weeks with blood oxygen below 95 %, and smoking when SCORE2 needs it. Values older than 18 months are not judged; they go on the recheck list.
2. **It skips what the data answers.** A 24-hour blood pressure measurement, Apple Watch exercise minutes, a weight series and a bone density scan answer their questions; a question answered in the last 12 months is not asked again. Each skip comes with its reason.
3. **It asks why a value may be what it is.** Each finding has its own questions: for NT-proBNP or creatinine, hard exercise in the 48 hours before that sample (asked per sample date); for Lp(a), whether relatives were tested; for LDL and ApoB, statin history and diet; for an exaggerated exercise blood pressure, family history and home readings.
4. **Your answers go into your graph**, after you confirm them, linked to the finding, the sample date and the codes they are about, and to the health risks when an answer is a known risk factor. SCORE2 then takes your smoking answer as its input.
5. **A brief for your family doctor**: each finding with its values and sources, the answers that change how to read it, the tests the plan suggests, the risk scores and three questions.

The rules, questions and queries live in [`health_graph/anamnesis.py`](../health_graph/anamnesis.py) and are generated into the Swift library, so the command line (`python -m health_graph anamnesis --db … --plan`) and the MCP server ask the same questions; the Swift and Python tests check that they agree.

## The Klarbefund skill and assessments

The prompts above run when you pick them. The **skill** runs when Claude sees it fits: you write "where are my risks?" or "I always feel tired", and Claude takes the personal anamnesis the same way every time. [`plugins/klarbefund/skills/klarbefund-anamnesis/SKILL.md`](../plugins/klarbefund/skills/klarbefund-anamnesis/SKILL.md) is the method only: read the risk profile, rank the protocols by it, prefill what the graph answers, ask the rest four at a time, check the data along the way, store the confirmed answers and findings. It holds no health data; every number comes from the graph through the extension's tools.

- **Claude Desktop and claude.ai:** in Klarbefund for Mac, step 3, *Add the Klarbefund skill to Claude* saves `klarbefund-anamnesis.zip`; add it in Claude under Customize → Skills → + → Upload a skill. The extension (the `.mcpb` the app installs) stays where the data is read; Claude Desktop does not load a plugin's local MCP servers, so the two travel separately.
- **Claude Code:** `/plugin install klarbefund --marketplace ma3u/relate-hackathon-team` (marketplace in [`.claude-plugin/marketplace.json`](../.claude-plugin/marketplace.json)).
- **Versioned with the app:** the skill in the app bundle is the one in the repository at that build; nothing is fetched at run time.

**Assessments** keep what a reading concluded. `save_assessment` hands over the findings you confirmed: `risk`, `treated` (values measured under a medicine or a diet), `data-quality` (a value that looks misread: check the paper), `discrepancy` (the watch and an answer disagree), `habit`, `ask-doctor`, `test`, each with a severity (info, watch, high). The app stores them as `(:Assessment)-[:HAS_FINDING]->(:Finding)`, each finding linked to its values (`ABOUT`), its health risks (`CONCERNS`), and the assessment to the newest response of each protocol it read (`BASED_ON`); see [SCHEMA.md](SCHEMA.md). `anamnesis_protocols` returns earlier assessments, so the next reading starts from them. Rules and Cypher: [`health_graph/assessment.py`](../health_graph/assessment.py), generated into the Swift library.

## The anamnesis protocols

Some questions are best asked the way doctors and studies ask them, so an answer means the same here as in a guideline or a Patient Summary. The graph holds them as their own category (`AnamnesisCategory`, see [SCHEMA.md](SCHEMA.md)): ten protocols, 63 questions, 58 SNOMED CT concepts.

| Protocol | Year | What it gives | Prefilled from |
|---|---|---|---|
| Life's Essential 8 (AHA) | 2022 | heart health, eight metrics of 0 to 100 (diet is scored with MEPA, not here) | Apple Watch exercise minutes and sleep, BMI, non-HDL cholesterol, HbA1c, blood pressure, smoking and medication answers |
| FINDRISC | 2003 | 10-year risk of type 2 diabetes (German: FINDRISK) | age, BMI, waist, Apple Watch minutes, every HbA1c and glucose value, earlier answers |
| AUDIT-C (WHO AUDIT) | 1998 | alcohol screen, cut-off 4 for men and 3 for women | an earlier "no alcohol" answer |
| MEDAS-14 (PREDIMED) | 2011 | closeness to the Mediterranean diet | — |
| PHQ-2 | 2003 | two-question mood screen, for "always tired" | — |
| Tobacco use (International Patient Summary) | | smoking status as LOINC 72166-2 with SNOMED CT values, amount, vaping, smoke at home | earlier answers; it feeds SCORE2 |
| Family history of heart disease (ESC 2021) | 2021 | premature (men before 55, women before 65), later in life, or none | earlier answers |
| Lipid-lowering medication | | statin or combination, and the months taken | marks the lipid values measured under it as treated |
| Eating pattern and fasting | | Mediterranean, low-carb, ketogenic, vegetarian, vegan; time-restricted eating, longer fasts | — |
| Plant-based diet (AHS-2, DGE 2024) | 2024 | the follow-up to vegetarian or vegan: the diet group as the Adventist Health Study 2 defines it (vegan, lacto-ovo, lacto, ovo, pesco, semi-vegetarian), each with its SNOMED CT concept, and how vitamin B12, iodine, omega-3, calcium and protein are covered; flags a diet without a reliable B12 source | the eating-pattern answer, the vitamin D answer; beside it the newest B12, folate, ferritin, haemoglobin, MCV, vitamin D, TSH values against the lab's range, and the tests not done yet (holotranscobalamin or MMA, iodine in urine) |

`anamnesis_protocols` returns them with their codes, points, bands, what can prefill each question and a critical note where newer evidence disagrees: MEDAS-14 gives a point for wine, which newer cohort analyses do not support; SCORE2 counts any current smoking, and one cigarette a day already carries about half the heart risk of 20; a family history that began at 70 is not a risk modifier. The `anamnesis_protocols` prompt prefills what the graph can answer, asks the rest, gives the score and stores the confirmed answers with `save_protocol_answers`, which hands them to Klarbefund for Mac through the app-group Inbox. The app checks, scores and stores them, and links each answer to its SNOMED CT concept and, when it was prefilled, to the value it came from. The 3D view asks the same protocols, and served from the vault it hands the answers over the same way.

Left out on purpose: STOP-Bang (sleep apnoea), whose owner requires permission even for clinical use.
