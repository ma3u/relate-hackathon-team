**For judges:** https://github.com/ma3u/relate-hackathon-team/blob/main/JUDGES.md (1, 5 and 15 minutes) · **Query the sample graph in your browser:** https://klarbefund.mabu.red/try/ · **Install the app:** iPhone (TestFlight) https://testflight.apple.com/join/ssADSXX6 · Android https://appdistribution.firebase.dev/i/794c9bdb3de357e0 · Windows (Microsoft Store) https://apps.microsoft.com/detail/9n03bjv0prjq · **Website:** https://klarbefund.mabu.red (with a narrated tour, in our own voices) · **Live 3D demo:** https://klarbefund.mabu.red/3d/ · **Interactive presentation:** https://klarbefund.mabu.red/slides.html · **Code and sample graph:** https://github.com/ma3u/relate-hackathon-team · **Video:** https://klarbefund.mabu.red/video/

*MyHealthCoach* is our project; **Klarbefund** is the app it ships as, on iPhone, Mac, Android and Windows.

## Problem Statement

Our health data lives in a dozen places: lab reports on paper, heart rate and sleep on an Apple Watch, PDFs from labs that spell their own name four ways. Every app that offers to connect them wants it in its cloud.

## Inspiration

We wanted one connected picture of our health **on hardware we own**, every number traceable to its source and compared with the guidelines. Relate, Neo4j's embedded graph database, made it possible: small enough for a phone app, the same Cypher on every device.

## What it does

1. **Scan:** Klarbefund on the iPhone reads a paper lab report on the device, codes every value with LOINC and keeps the page and line it came from. A wrong digit is one tap to fix, and the same test from different labs becomes one line over the years.
2. **Graph on the phone:** Relate builds the graph inside the app, each value written with Cypher `MERGE` in one transaction. Under iOS data protection, never in a backup, never sent anywhere.
3. **Klarbefund for Mac:** paired by QR code (pinned certificate, secret token), over your own Wi-Fi (or a **USB cable**), into a graph sealed with AES-256-GCM whenever the app is closed.
4. **Android and Windows:** the same graph and the same QR pairing, the key in the Android Keystore (StrongBox) or the TPM. Android is a beta on Firebase; Windows is in the Microsoft Store.
5. **Knowledge in the graph:** 173 reference ranges (official and optimal), 6 health risks and 6 risk scores (SCORE2, eGFR CKD-EPI 2021, FIB-4, TyG index, TG/HDL ratio, urine albumin/creatinine ratio), each score linked to the values it used and the studies behind it.
6. **Evidence and guidelines:** a newer study changes a link in the graph only after three checks: its form, its precision, and a person's judgement of its risk of bias. The German guideline comes first; a Norwegian one appears next to it only for a stated reason, never in its place.
7. **3D graph:** one click opens the whole graph in 3D. It starts on my main risk, then walks through the evidence, the anamnesis, my values on a time spiral and the scanned documents.
8. **Ask:** the anamnesis starts from what stands out in my values and asks only what they can't tell, with validated questionnaires. Then an AI of my choice (Claude Desktop, Claude Code, ChatGPT, Gemini CLI or a local model in LM Studio) reads the graph over MCP, read-only, and answers with its sources. With a cloud AI, only the rows an answer needs leave the Mac; with a local model, nothing does.
9. **Doctor's visit:** Klarbefund for Mac puts what matters on one printable page: what to discuss first, a chart for each red value with its target and source, and my questions at the end.
10. **Research:** under the European Health Data Space, research on many people's graphs belongs in a secure processing environment, where the analysis goes to the data and only reviewed aggregates leave. The same graph code runs there ([README: For research](https://github.com/ma3u/relate-hackathon-team#for-research-klarbefund-in-a-trusted-research-environment)).

## Where Relate does the work

Relate is the app's database on every device, not a cache next to it. The same Cypher, written once in Python, runs on five runtimes; parity tests fail if they drift apart.

- **iPhone and Mac (Swift on Relate's FFI):** each scanned report is one transaction; `MERGE` on its ids, so a report sent twice is stored once. One `.rl` file per person, sealed with AES-256-GCM when the Mac app closes.
- **Android (Kotlin, our JNI bridge to Relate's C library) and Windows (C#, Relate.Net):** the same statements, generated from the Python reference.
- **Every number traceable:** one walk from a value to its report, the scanned document and the line on the paper.
- **Search:** a `FULLTEXT INDEX` on printed labels and LOINC names, so "cholesterin" finds the LDL values. Uniqueness constraints and indexes keep patients, reports and codes single.
- **Vector search:** labs print the same test under many names. A `VECTOR INDEX` on 259 German and English lab names (256-dimension character-trigram vectors, computed offline, no model download) maps "Chol. ges." to total cholesterol, LOINC 2093-3, so a value printed in yet another way still joins the knowledge layer.
- **Knowledge in the same graph:** guideline ranges, risks, studies and recommendations sit next to the values, and a computed score links to the exact observations it used: "which values was my score calculated from?" is one Cypher walk.
- **Any AI, read-only:** `relate serve --mcp --read-only`, or our own MCP server in Klarbefund for Mac, which opens a read-only snapshot and rejects any write.
- **In the browser:** Relate's WebAssembly build runs the sample graph at https://klarbefund.mabu.red/try/, no install, vector search included.

Each with its file in the repository: https://github.com/ma3u/relate-hackathon-team#where-relate-does-the-work

## How we built it

One Swift library on Relate runs on iPhone and Mac; Android uses Relate through a JNI bridge in Kotlin, Windows through Relate.Net in C#. The model and queries were written in Python first; the Swift Cypher is generated from it and checked by a parity test. FHIR R4, LOINC, UCUM and OMOP throughout; SwiftNIO for the TLS receiver; Apple's usbmux protocol for the cable; 3d-force-graph for the 3D view. Built with Claude Code (Anthropic); the video and the website's tour narrated in our two cloned voices with ElevenLabs. The Klarbefund scanner app existed before the hackathon; everything Relate (the graph on the phone, the Mac app and receiver, the Android and Windows apps, the knowledge layer, the scores, the evidence and guidelines, Claude over MCP) was built during it.

## Challenges we ran into

- An open Relate reader blocked the writer: Claude now reads a snapshot.
- iOS rejected our TLS certificates (explicit EC curve parameters) before any pinning ran.
- No shared Wi-Fi on a hotspot, so we built the USB path.
- Demo data leaked into a real graph once; demo launches now have their own pairing.
- Real data is messy: a report scanned twice, units in g/L vs mg/dL. Each measurement now counts once, and units convert only where exact.
- Text in the graph reaches an AI, and a scanned report or an earlier answer could address it. The MCP tools now strip hidden characters and withhold any value that reads like an instruction: graph text is data, never an instruction.

## Accomplishments that we're proud of

- Shipped on all four target systems: iPhone and Mac on TestFlight, Android as a Firebase beta, Windows in the Microsoft Store.
- The same graph on iPhone, Mac, Android and Windows, kept honest by 355 tests in CI (257 Python, 98 Swift).
- Real data end to end: 28 lab reports and two years of Apple Watch weeks.
- Every score points at its evidence; SCORE2 matches the paper's published examples.
- No cloud on the way, and Claude found gaps in our graph that we then fixed.

## What we learned

A graph makes provenance natural: "which values was my score calculated from?" is one Cypher walk. An LLM is a good auditor of your own data. And privacy is a design, not a setting.

## What's next

- Next goal is to improve the document scanning with additional measures
- A way to donate my graph to research, anonymised, in a secure processing environment, only when I decide.
- We will register this as Open-Source Eclipse Incubation Project. We are looking for more contributors.

*Not a medical device: the scores are estimates, not a diagnosis.*
