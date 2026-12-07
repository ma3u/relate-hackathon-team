# For the judges: try it in 1, 5 or 15 minutes

**MyHealthCoach** is the project; **Klarbefund** is the app it ships as. A person scans their paper lab reports on the iPhone. Relate, Neo4j's embedded graph database, keeps every value as a graph on the person's own devices: linked to the report and the line it was read from, to its LOINC code, to guideline reference ranges, health risks and published risk scores. An AI of their choice reads that graph read-only over MCP. Nothing goes to a cloud.

Everything below uses the **synthetic sample graph** [`examples/health-graph/health.rl`](examples/health-graph/health.rl). It is one Relate file, built from the fixtures in [`fixtures/`](fixtures/); no real person is in it.

## 1 minute: in the browser, nothing to install

| What | Where | What to look at |
|---|---|---|
| **Relate in your browser** | [klarbefund.mabu.red/try/](https://klarbefund.mabu.red/try/) | Relate's WebAssembly build loads the sample graph in your tab. Click the preset queries (provenance, risk markers, a score and the values it used, how risks raise each other, full-text search, and vector search on a printed lab name you type), or write your own Cypher. Each preset names the file in this repository that runs the same query. |
| **The 3D view** | [klarbefund.mabu.red/3d/](https://klarbefund.mabu.red/3d/) | The graph as Klarbefund for Mac shows it: the main risk in the middle, sized by the newest values on its markers. Click a risk, then a marker, then a value, down to the scanned report. |
| **The demo video** | [klarbefund.mabu.red/video/](https://klarbefund.mabu.red/video/) | iPhone → Mac → Claude, end to end, with synthetic data. |

## 5 minutes: the Relate CLI and the Python reference on your machine

Needs `curl` and [`uv`](https://docs.astral.sh/uv/). macOS or Linux.

```bash
curl -sSfL https://relatedb.ai/install.sh | bash        # the relate CLI (1.5 or later), signature-checked, into ~/.local/bin
git clone https://github.com/ma3u/relate-hackathon-team && cd relate-hackathon-team
DB=examples/health-graph/health.rl
```

**1. The health risks and how many of the person's values are markers of each.** One walk across three relationship types:

```bash
relate query --database $DB --read-only --mode table <<< "
MATCH (h:HealthRisk)<-[:MARKER_OF]-(:LoincCode)<-[:CODED_BY]-(o:Observation)
RETURN h.name AS risk, count(o) AS values ORDER BY values DESC"
```

```
| "Cardiovascular disease"        | 15 |
| "Type 2 diabetes"               | 13 |
| "Low cardiorespiratory fitness" | 12 |
| "Chronic kidney disease"        | 5  |
| "Liver fibrosis"                | 4  |
```

**2. Every number is traceable.** A value, its report, the lab, the scanned document and the line on the paper:

```bash
relate query --database $DB --read-only --mode table <<< "
MATCH (o:Observation {code:'2089-1'})<-[:HAS_RESULT]-(dr:DiagnosticReport)-[:DERIVED_FROM]->(doc:DocumentReference)
RETURN o.effectiveDate AS date, o.valueQuantity AS ldl, o.sourceLine AS line, dr.performer AS lab, doc.title AS document
ORDER BY date"
```

**3. A score and the exact values it was calculated from.** One walk from the person to each stored score and its inputs:

```bash
relate query --database $DB --read-only --mode table <<< "
MATCH (:Patient)-[:HAS_SCORE]->(s:ScoreResult)-[:OF]->(rs:RiskScore), (s)-[:FROM]->(o:Observation)
RETURN rs.name AS score, s.value AS result, collect(o.display) AS usedValues"
```

```
| "SCORE2" | 5.54 | ["Blutdruck systolisch", "HDL-Cholesterin", "Cholesterin gesamt"] |
| "FIB-4"  | 1.03 | ["Thrombozyten", "GPT (ALAT)", "GOT (ASAT)"]                      |
| …        |      |                                                                   |
```

**4. A lab name printed in yet another way still finds its code** (vector search). Each printed name is a 256-dimension vector of character trigrams, computed offline; Relate's `VECTOR INDEX` finds the nearest known names:

```bash
uv run python -m health_graph match-name --db $DB "Chol. ges."
```

It answers total cholesterol, LOINC 2093-3, at 0.72 via "Gesamt-Chol.". Try "GPT (ALAT)", "Kreatinin i.S." or "HbA1c (IFCC)"; something that is no lab test, like "Steuerberater", stays below the 0.6 threshold. The same search runs in the browser at [/try/](https://klarbefund.mabu.red/try/).

**5. Full-text search, the way a person asks** ("cholesterin", German for cholesterol), through Relate's `FULLTEXT INDEX` on printed labels and LOINC names:

```bash
uv run python -m health_graph query --db $DB search --param q=cholesterin
```

**6. Ask it with Claude.** Add this as an MCP server in Claude Desktop or Claude Code, then ask "Which of my values are outside the guideline range, and where does each come from?" (more questions to try: [docs/demo/claude-desktop-questions.md](docs/demo/claude-desktop-questions.md)):

```bash
relate serve --mcp stdio --database examples/health-graph/health.rl --read-only
```

There is no API key to enter: you sign in to Claude Desktop with your own account, and any Claude model works. ChatGPT, Gemini CLI and a local model in LM Studio connect the same way ([docs/MAC.md](docs/MAC.md)).

**7. Run the tests** (the Python reference; CI also runs the Swift tests on macOS):

```bash
uv run --with pytest pytest -q
```

More named queries: `uv run python -m health_graph list`. The schema, with every label and relationship: [docs/SCHEMA.md](docs/SCHEMA.md).

## 15 minutes: the apps

| Device | How | What happens |
|---|---|---|
| iPhone + Mac | [TestFlight: testflight.apple.com/join/ssADSXX6](https://testflight.apple.com/join/ssADSXX6), one link for both apps | Klarbefund scans a paper lab report and keeps its own Relate graph on the phone. *Export to my Mac* pairs by QR code. Klarbefund for Mac shows the graph, the 3D view, the doctor's letter, and connects Claude Desktop with one click. Walkthrough: [docs/MAC.md](docs/MAC.md). |
| Android | [Firebase App Distribution beta](https://appdistribution.firebase.dev/i/794c9bdb3de357e0) | The same graph and QR pairing; the key in the Android Keystore. Source: [`apps/android`](apps/android). |
| Windows | Builds from [`apps/windows`](apps/windows) ([build steps](apps/windows/README.md)); not in the Microsoft Store yet | The same graph through Relate.Net; the key in the TPM. |

## Where to look, per judging criterion

| Criterion | Where to look |
|---|---|
| **Relate and connected context** (30) | [Where Relate does the work](README.md#where-relate-does-the-work): one Cypher model on five runtimes (Python, Swift on iPhone and Mac, Kotlin over JNI on Android, C# on Windows, WebAssembly in the browser), constraints, indexes, full-text search, a vector index for printed lab names, transactions, `MERGE`-based idempotent import, read-only snapshots for MCP. The 1- and 5-minute paths above run with Relate exactly as described. |
| **Functionality and completeness** (25) | The whole way works: scan → graph on the phone → paired copy on the Mac → 3D view, doctor's letter, anamnesis → Claude over MCP. iPhone and Mac in TestFlight, Android in beta. The tests: `uv run --with pytest pytest -q` and the Swift suite in [`swift/Tests`](swift/Tests), all in CI. |
| **Usefulness** (20) | [Who it helps](README.md#who-it-helps): a person whose lab results are spread over paper and PDFs, who wants to understand them before a doctor's visit without handing them to a cloud. Used end to end on real data: 28 of the author's own lab reports and two years of Apple Watch weeks, which never left the author's devices. |
| **Documentation and reproducibility** (15) | This page, the [README](README.md), [docs/INSTALL.md](docs/INSTALL.md) (setup with screenshots), [docs/SCHEMA.md](docs/SCHEMA.md), [docs/MCP.md](docs/MCP.md), [docs/SWIFT.md](docs/SWIFT.md). |
| **Creativity** (10) | Relate as the database *inside* a health app on the phone, the same file on every device, sealed when the app closes; the knowledge layer (guidelines, studies, scores) lives in the same graph as the person's values, so "which values was this score calculated from?" is one walk. |

## Honest limits

- Not a medical device. It explains values and prepares questions for a doctor; it does not diagnose.
- The Windows app builds from source but is not in the Microsoft Store yet.
- The demo video is about two and a half minutes.
- The scanner app existed before the hackathon; everything Relate in it was built during the hackathon ([README](README.md#built-with-and-what-was-built-during-the-hackathon)).
