# Local health graph: schema & week-1 proof

What's built (week 1, Nov 11–17): **Klarbefund FHIR R4 Bundles → a local Relate store (`health.rl`) → demo queries**, in Python, with tests. The Swift port (week 2) will write the same graph from the iPhone.

```bash
.venv/bin/python -m health_graph import --db health.rl fixtures/fhir/*.json
.venv/bin/python -m health_graph query --db health.rl trend --param loinc=4548-4
.venv/bin/python -m pytest -q
```

```text
fixtures/fhir/2026-03-12-labor-beispielstadt.json: report rpt-2026-03-12, 7 values (0 Hub-ready)
fixtures/fhir/2026-06-10-praxis-muster.json: report rpt-2026-06-10, 7 values (6 Hub-ready)
fixtures/fhir/2026-09-04-praxis-muster.json: report rpt-2026-09-04, 7 values (6 Hub-ready)
OMOP: omop_persons=1, omop_measurements=18, omop_coded=18
```

## Model

```mermaid
flowchart LR
  P((Patient)) -- HAS_DIAGNOSTIC_REPORT --> DR((DiagnosticReport))
  P -- HAS_OBSERVATION --> O((Observation))
  DR -- HAS_RESULT --> O
  DR -- DERIVED_FROM --> DOC((DocumentReference))
  DR -- PERFORMED_BY --> ORG((Organization))
  PV((Provenance)) -- TARGET --> DR
  O -- CODED_BY --> LC((LoincCode))
  LN((LabName)) -- NAMES --> LC
  O -- IDENTIFIES --> TX((NcbiTaxon))
  P -- MAPPED_TO --> OP((OMOPPerson))
  O -- MAPPED_TO --> OM((OMOPMeasurement))
  OP -- HAS_MEASUREMENT --> OM
  OM -- CODED_BY --> LC
  O -- SAME_AS --> O
  RS((RiskScore)) -- ESTIMATES --> HR((HealthRisk))
  RS -- USES --> LC
  LC -- MARKER_OF --> HR
  RR((ReferenceRange)) -- APPLIES_TO --> LC
  RR -- SOURCED_FROM --> ST
  HR -- RAISES_RISK_OF --> HR
  ST((Study)) -- ABOUT --> HR
  ST -- EXAMINES --> LC
  ST -- INFORMS --> RS
  ST -- CITES --> ST
  ST -- HAS_RECOMMENDATION --> GR((GuidelineRecommendation))
  GR -- MENTIONS --> LC
  GR -- MENTIONS --> RS
  GR -- ANSWERS --> CQ((ClinicalQuestion))
  P -- HAS_SCORE --> SR((ScoreResult))
  SR -- OF --> RS
  SR -- FROM --> O
  QI((QuestionnaireItem)) -- INFORMS --> HR
  P -- HAS_RESPONSE --> QR((QuestionnaireResponse))
  QR -- HAS_ANSWER --> A((Answer))
  A -- ANSWERS --> QI
  A -- RISK_FACTOR_FOR --> HR
  A -- BASED_ON --> LC
  SR -- FROM_ANSWER --> A
  AC((AnamnesisCategory)) -- HAS_PROTOCOL --> AP((AnamnesisProtocol))
  AP -- HAS_ITEM --> PI((ProtocolItem))
  AP -- INFORMS --> HR
  PI -- CODED_BY --> LC
  PI -- ANSWER_CODE --> SC((SnomedCode))
  QR -- RESPONDS_TO --> AP
  A -- ANSWERS --> PI
  A -- CODED_BY --> SC
  A -- PREFILLED_FROM --> O
```

| Layer | Label | Key (unique) | Notable properties |
|---|---|---|---|
| L3 FHIR | `Patient` | `id` | no names, ever; `birthYear` (year only) and `gender` only when the person switches on *Send year of birth and sex* in Klarbefund (for OMOP and risk scores) |
| | `DiagnosticReport` | `resourceId` = `<patient>-<reportId>` | `reportId`, `status`, `effectiveDate`, `performer` |
| | `Observation` | `resourceId` = `<patient>-<reportId>-<n>` | **Hub contract:** `code, display, valueQuantity, unit, referenceLow/High/Text, effectiveDate, category, status, sourceKind, performer, sourceReport, contributedBy`. **Local extras:** `comparator, sourceLine, ocrConfidence, verifiedByPatientAt, originalReading, unmappedReason, hubEligible, repeatedOnReport, duplicateOf` |
| | `DocumentReference`, `Provenance` | `resourceId` | title/created · activity/agent |
| | `Organization` | `name` | the lab or practice |
| L4 OMOP | `OMOPPerson` | `id` = `omop-person-<patient>` | `yearOfBirth`, `genderConceptId` |
| | `OMOPMeasurement` | `id` = `omop-meas-<obs resourceId>` | `measurementConceptId = 0`, `measurementSourceValue` = LOINC, `valueAsNumber`, `unitSourceValue`, `rangeLow/High` |
| L5 Ontology | `LoincCode` | `code` | `display` |
| | `LabName` | `id` = `<normalized>\|<loinc>` | `text` (a name as labs print it), `normalized`, `source` (curated, loinc, anamnesis, anamnesis-de, observation), `embedding` (256 numbers, in the vector index `lab_name_embedding`); `NAMES` its `LoincCode`. See [Printed lab names to LOINC](#printed-lab-names-to-loinc-vector-search) |
| | `NcbiTaxon` | `code` | `display` (microbiome organisms; LOINC has no term for them) |
| Knowledge | `HealthRisk` | `id` | cardiovascular, diabetes, kidney, liver, bone (osteoporosis), fitness |
| | `RiskScore` | `id` | SCORE2, eGFR (CKD-EPI 2021), FIB-4, TyG, TG/HDL ratio, urine albumin/creatinine ratio (uACR); `source`, `demographics`; `USES` the LOINC codes of its inputs |
| | `ReferenceRange` | `analyteKey\|ucum\|sex\|validFrom` | `guidelineLow/High` (official), `optimalLow/High` (lowest-risk band), `basis` (guideline, consensus, cohort), `summary`, `sourceLabel/Url/Year/Pmid/Doi`, `validFrom`, `validUntil`, `supersededBy`; `SOURCED_FROM` its `Study`; from Klarbefund's `reference-ranges.ts`, quoted unchanged |
| | `Study` | `id` | `citation`, `title`, `year`, `design`, `url` (DOI), `pmid`, `pubmedUrl`; the evidence behind a `RAISES_RISK_OF` link, `ABOUT` both risks it connects, `EXAMINES` the markers it measured or recommends, `INFORMS` the risk scores it bears on; `kind` (study or guideline), `topics` (Liver, Kidney, Heart and vessels …); `CITES` the other sources it cites (OpenAlex) |
| | `Study` (German guideline) | `id` | `publisher`, `register` (AWMF or NVL number), `guidelineClass` (S3), `version`, `adoptedDate`, `validUntil`, `earliestValidUntil` (the first chapter to expire), `validity` (active, partly-expired), `referencesCount`, `evidenceMedianAge`, `newestCitedYear`, `currency` (where it is behind); metadata and reference list only, never guideline text ([evidence.py](../health_graph/evidence.py)); `CITES {source: 'reference list'}` the studies in this graph its printed reference list names; `DISAGREES_WITH {topic, summary}` another guideline that answers the same question differently |
| | `GuidelineRecommendation` | `id` = `<register id>:<box number>` (`nvl-009:3-4`, `nvl-009:3-2a` for part a of a box) | one recommendation box of a German guideline, as [guidelines.py](../health_graph/guidelines.py) extracts it from the PDF on the person's Mac: `number`, `type` (recommendation, statement), `basis` (evidence, consensus), `status` (neu/bestätigt/modifiziert 2023), `grade` as printed (NVL: ⇑⇑ ⇑ ⇔ ⇓ ⇓⇓, a symbol font decoded with the guideline's own legend; DEGAM: A, B, 0, EK), `strength` (soll … soll nicht, from the wording where the grade is a letter), `consensus` (starker Konsens …), `dissent` (other societies dissent in the box), `direction` (do, do not, open), `gradeLetter`, `section` (chapter number), `page`, `printedPage`, `pdfUrl` (the publisher's PDF at that page), `wordingSha256`, `needsReview` and `reviewReasons` (a check failed: never shown as a recommendation), `shortVersion` (same wording in the short version?), `guidelineTitle`, `guidelineVersion`, `checkedAt`. **No wording**: the publishers' imprints require written consent to store guideline text, so the record holds facts and the link to the page. `HAS_RECOMMENDATION` from its guideline `Study` (matched on `register` and `version`); `MENTIONS {term}` the `LoincCode`s of the lab values its wording names and the `RiskScore` (SCORE2) when it turns on the cardiovascular risk (a lexical link: it names the value, it does not say the recommendation applies to a person) |
| | `Study` (another country's guideline) | `id` | the same fields, plus `country` (NO), `language`, `interface` (api), `riskModel` (NORRISK 2), `licence` and `licenceClass` (open, quote-with-attribution, non-commercial, permission; every guideline carries them, the German ones `permission`). Helsedirektoratet's guideline on preventing cardiovascular disease, read through its open API by [norway.py](../health_graph/norway.py); its recommendations are `GuidelineRecommendation`s with `id` `hdir-hjerte-kar:<HAPI id>`, `grade` sterk or svak (GRADE), `strength` strong or weak, `status` the last professional change, `pdfUrl` the recommendation's page, and `codes` (SNOMED-CT, ICD-10, ICPC-2 as `system|code`) |
| | `ClinicalQuestion` | `id` (`q-ldl-target`) | `topic`, `title`, `population`, `intervention`, `reasons`: why another country's answer may be shown next to the German one (disputed by another guideline, dissent inside the German guideline, a newer study through the gate); empty means the German answer stands alone ([evidence.py](../health_graph/evidence.py) `QUESTIONS`). Its rule for whom it concerns: `ageMin`, `ageMax`, `answerLink` with `answerCodes` (an anamnesis answer), `notMeasured` (LOINC codes: a value already measured answers it) and `note` (what the graph cannot know). `QUESTIONS_FOR_ME` in [guidelines.py](../health_graph/guidelines.py) reads the rule against the person: yes, no, measured or unknown, nothing stored (`python -m health_graph.guidelines mine --db …`; Swift `questionsForMe(year:)`). `ANSWERS` from each recommendation that answers it, German or not (issue #23) |
| | `Study` (conflicts of interest, funding) | `id` | on a guideline: `interestRating` of `interestRatingMax` (Leitlinienwatch: 11 to 18 good, 6 to 10 caution, 0 to 5 needs reform), `interestRatedBy`, `interestRatedAt`, `interestRatingUrl`, `interestShare` (the share of authors with relevant conflicts), `interestSummary`; on a trial: `funder` as its registry or abstract names it ([evidence.py](../health_graph/evidence.py) `INTERESTS`, `FUNDERS`). A conflict of interest is not proof of influence |
| | `BEARS_ON` | `{finding, summary}` | (:Study)-[:BEARS_ON]->(:ClinicalQuestion): a trial, meta-analysis or critique that bears on a question, whatever its gate status; for `q-ldl-target` every trial that randomised people to an LDL target (LODESTAR, Treat Stroke to Target, EMPATHY), CTT 2010, the EAS 2017 consensus and two critiques of targets (`BEARS_ON` in evidence.py) |
| | `Study` (appraised) | `id` | `publicationStatus` (ok, retracted, expression of concern …) and `statusCheckedAt` from PubMed; `studyType` and `studyTypeDe` (clinical trial of a drug with its phase I to IV, a trial of a treatment strategy without a drug phase, an observational study, which shows an association and not what a treatment does, or a meta-analysis), `clinicalTrial`, `phase`, `randomised`, `masking`, `registryId`, `registryUrl`, `registeredAfterStart`, `registryCheckedAt` from ClinicalTrials.gov (issue #34; `python -m health_graph registry` checks them again); `appraisalQuestion`, `appraisalVerdict`, `certainty` (GRADE wording), `appraisalChecked` (facts checked by code), `appraisalOpen` (judgement left to a person), `appraisedAt`, `appraisalSource`; `gatePassed`, `gateStatus` (passed, provisional, failed), `gateReasons`, `gateOpen`, `gatePrecision` (with the p-value its interval implies, Altman & Bland): the quality gate a newer study must pass before it is set against a guideline, in three layers: form (peer reviewed, not retracted, a randomised trial or meta-analysis registered in advance, or a prospective cohort with a registered, prespecified analysis), precision after GRADE (a 95% CI that does not hold both no effect and an appreciable one, 400 events or 800 participants, no pooled trials under 50 people) and a risk-of-bias judgement by a person (RoB 2, ROBINS-E, AMSTAR 2); `AFTER_CUTOFF_OF {topic, summary, provisional}` a guideline adopted before it, only when form and precision pass, `provisional` until a person has judged the risk of bias: flagged, never applied in the guideline's place |
| | `ScoreResult` | `<patient>-<score>` | `value`, `band`, `light`, `computedAt`, `demographics`; `FROM` the exact Observations it used |
| | `Knowledge` | `id` | `fingerprint` of the seeded facts, so seeding runs only when they change |
| Anamnesis | `Questionnaire`, `QuestionnaireItem` | `id`, `<questionnaire>\|<linkId>` | the questions (`text`, `options`, `labels`, `riskFactors`), each `INFORMS` the health risks it bears on; the same for everyone |
| | `QuestionnaireResponse` | `<patient>\|<questionnaire>\|<authored>` | `authored`, `status`, `source`; one per sitting, earlier ones kept as history |
| | `AnamnesisCategory` | `id` = `anamnesis-protocols` | the category of validated protocols; `version`, a fingerprint, so seeding runs only when they change |
| | `AnamnesisProtocol` | `id` (`le8`, `findrisc`, `audit-c`, `tobacco`, `medas`, `family-cvd`, `lipid-therapy`, `diet-pattern`, `plant-based`, `phq-2`) | `name`, `title`, `kind` (score or history), `year`, `source`, `pmid`, `doi`, `licence`, `why`, `critical` (where newer evidence disagrees), `method`, `bandFrom/Labels/Meanings`; `CODED_BY` its LOINC panel and SNOMED CT assessment scale, `INFORMS` the health risks |
| | `ProtocolItem` | `<protocol>\|<linkId>` | `text`, `type`, `options`, `labels`, `points`, `optionSnomed`, `optionLoinc` (LOINC answer codes), `prefill` (what in the graph answers it), `enableWhen`; `CODED_BY` its LOINC question code and SNOMED CT observable, `ANSWER_CODE {option}` the SNOMED CT concept each option asserts |
| | `SnomedCode` | `code` | `display`, `semanticTag`; SNOMED CT International Edition, every code checked active (Nov 2026) |
| | `Assessment` | `<patient>\|assessment\|<authored>\|<hash>` | `authored`, `source`, `title`, `summary`, `findings` (count): what a reading concluded; `HAS_FINDING` its findings, `BASED_ON` the newest response of each protocol it read |
| | `Finding` | `<assessment>\|<order>` | `order`, `kind` (risk, treated, data-quality, discrepancy, habit, ask-doctor, test), `severity` (info, watch, high), `title`, `text`; `ABOUT` the Observations, `CONCERNS` the health risks |
| | `Answer` | `<response>\|<linkId>[@<date>]` | `codes`, `labels`, `text`, `riskFactor`, `question` (as asked), `findings`, `context` (the sample date); `ANSWERS` its item, `RISK_FACTOR_FOR` the risks when the answer is a known risk factor, `BASED_ON` the LOINC codes it was read from |

Files: [`health_graph/schema.cypher`](../health_graph/schema.cypher) (constraints, indexes, 2 full-text indexes) · [`health_graph/omop.cypher`](../health_graph/omop.cypher) · [`health_graph/fhir.py`](../health_graph/fhir.py) (pure parser) · [`health_graph/store.py`](../health_graph/store.py) (writes) · [`health_graph/queries.py`](../health_graph/queries.py).

### Why these names

- **Observation keys and properties copy the Hub's `storeReportRows`** (`ui/src/lib/patient/app-observations.ts` in MinimumViableHealthDataspacev2), *not* the design spec. A later `relate push` of a report's subgraph lands exactly where the app's `POST /api/patient/app/record` would put it.
- **Re-importing a report replaces it** (delete by `sourceReport`, then MERGE), the same rule the Hub uses. Imports are idempotent, and the tests check this.
- **Duplicates are counted once, never deleted.** A value printed twice on one report (microbiome reports list a species in an overview and again in detail) becomes one `Observation` with `repeatedOnReport`. The same measurement in two reports (one sheet scanned twice, or one result printed on two documents of a visit: same LOINC code or printed label, day, value, comparator and unit) stays in both, but one copy is kept and the others get `duplicateOf` and `SAME_AS` to it, preferring the laboratory's digital file over a scan. `trend`, `analytes` and the OMOP transform count the kept copy only; `duplicates` lists the rest. Found in a real graph on Nov 12, 2026: one report scanned twice, two documents of one test day sharing 6 values, a body measurement entered twice, 13 repeated rows on one report.
- **The knowledge layer** (`health_graph/knowledge.py`, `python -m health_graph knowledge`) is the same for everyone and sits next to the person's data: which scores estimate which health risk and from which measures, which measures a guideline names as markers of a risk (each `MARKER_OF` carries its source), and Klarbefund's sourced reference ranges, an official guideline range and, where the source names one, an optimal band. `health_graph/reference_ranges.json` is exported from MinimumViableHealthDataspacev2 with `npm run export:reference-ranges` in `services/epa-ingest`; refresh it there, never edit it here. The range a laboratory printed stays on the Observation and is shown alongside, never replaced. **Ranges are versioned and sourced:** each is `SOURCED_FROM` a `Study` node for its guideline or study (DOI and PubMed, the same kind of node as the risk links' evidence), and carries the edition's `validFrom`; when a newer edition drops or changes it, the old range stays with `validUntil` and `supersededBy`, so a value measured back then can still be explained (first case: the Endocrine Society's 2011 vitamin D thresholds, superseded on 2024-06-03). Compare a value with the range that applied on its date. Reseeding prunes range ids the table no longer has.
- **The risks raise each other** (`RAISES_RISK_OF`, query `risk_links`): fatty liver disease and fibrosis raise the risk of cardiovascular disease, type 2 diabetes and CKD; diabetes that of cardiovascular disease, CKD, liver fibrosis and hip fracture; CKD that of cardiovascular disease and bone disease; fitness lowers cardiovascular risk. That is the cardiovascular-kidney-metabolic (CKM) picture of the AHA's 2023 advisory. Each link carries the study's own effect size where there is one (`measure`, `estimate`, `ciLow/High`; observational, so an association, not proof of cause), a plain-language `summary`, and the ids of its `Study` nodes (meta-analyses, pooled cohorts, guidelines, each with its DOI, checked against Crossref, and its PubMed id). Each study also `EXAMINES` the LOINC codes it measured or recommends and `INFORMS` the scores it bears on, so a lab value leads to its evidence in one query (`evidence`, param `loinc`).
- **Score results are stored with their inputs** (`python -m health_graph scores`): a `ScoreResult` points at the exact Observations it used, so "what is my SCORE2 and from which values" is one query.
- **The anamnesis** (`health_graph/anamnesis.py`, `python -m health_graph anamnesis --db … --plan`) starts from the person's data: findings (the newest value of each analyte against the guideline range valid on its date, FIB-4 of one visit, an exaggerated exercise blood pressure, low blood oxygen weeks, a score input only the person knows), what the graph already answers, and only the questions those findings raise. It is modelled on FHIR `Questionnaire` and `QuestionnaireResponse`; each question `INFORMS` the health risks it bears on, an answer that is a known risk factor points at those risks (`RISK_FACTOR_FOR`), and an answer points at the codes of the finding it was asked about (`BASED_ON`), with `findings` and, for a question about one sample, its date in `context`. A code that is not one of the question's options is refused. `scores` takes smoking from the latest answer when `--smoker` is not given, and SCORE2 then points at that answer (`FROM_ANSWER`). Klarbefund for Mac offers the same as an MCP skill (see [MCP.md](MCP.md#the-anamnesis-skill)). The rules and questions are in the repo; the answers belong to one person and go only into their own store.
- **The anamnesis protocols** (`health_graph/protocols.py`, `python -m health_graph protocols --db … --plan`) are their own category: Life's Essential 8 (AHA 2022), FINDRISC (2003), AUDIT-C (1998), MEDAS-14 (PREDIMED, 2011) and PHQ-2 (2003) with their published points and bands, and structured history coded as FHIR does: tobacco as the International Patient Summary records it (LOINC 72166-2), family history read by the ESC 2021 rule (premature: men before 55, women before 65), lipid-lowering medication with dates (so values measured under it read as treated), eating pattern and fasting, and its follow-up for a plant-based diet (the AHS-2 diet group, and how the nutrients DGE 2024 names critical are covered, read beside the person's own B12, folate, ferritin, vitamin D and TSH values). Every question carries its LOINC code where one exists, every answer the SNOMED CT concept it asserts. `plan()` prefills what the graph holds (age, BMI, waist, non-HDL cholesterol, HbA1c, blood pressure, Apple Watch exercise minutes and sleep, earlier answers), says where each prefilled answer came from, ranks the protocols by the person's own findings and gives the score so far with the range it can still reach. A stored response carries `protocol`, `score`, `band`, `flag`; each answer `CODED_BY` its SNOMED CT concept and, when prefilled, `PREFILLED_FROM` the Observation; a response whose band is a risk points at the risks (`RISK_FACTOR_FOR`). Shared questions (`smoking`, `lipid-medication`, `family-lipids`) use the anamnesis's codes, and the family history also writes `family-cvd`, so the data-driven anamnesis and SCORE2 read the same answers. STOP-Bang is left out: its owner requires permission even for clinical use.
- **`hubEligible`** applies the Hub's acceptance rules locally (status `preliminary`, LOINC code, number, UCUM unit, date). A `lab-issued-digital` report is `final`, so the Hub's sandbox would refuse it: `0 Hub-ready` above is correct.
- **New in this project** (proposals, not in the Hub yet): `HAS_DIAGNOSTIC_REPORT`, `HAS_RESULT`, `DERIVED_FROM`, `PERFORMED_BY`, `TARGET`, `IDENTIFIES`, `Organization`, `NcbiTaxon`.
- **OMOP transform** is ported from the Hub's `fhir-to-omop-transform.cypher` (plain MERGE/SET, no APOC), but reads `valueQuantity`/`effectiveDate`. The Hub's version reads `value`/`dateTime`, so it currently maps app values to 0 with no date (worth a Hub fix).

## Queries (`python -m health_graph list`)

| Name | Shows |
|---|---|
| `reports` | each report: date, lab, document, source kind, values, Hub-ready count, values also in another report |
| `trend --param loinc=…` | one analyte over time, each measurement once (`alsoInOtherReports` counts the copies), with the printed range, source, patient verification and lab. **No normal/abnormal verdicts** (not a medical device) |
| `analytes` | every coded analyte, how often it was measured, first and last date |
| `duplicates` | values found in more than one report: where the kept copy is and where the copy was found |
| `unmapped` | values without LOINC, with the reason and the NCBI taxon |
| `provenance --param resourceId=…` | the line on the paper, OCR confidence, correction ("30 kg" → 80 kg), document, agent |
| `search --param q=…` | full-text over German labels, source lines **and** LOINC names: `weight` finds *Körpergewicht*, `cholesterol` finds *LDL-Cholesterin* |
| `scores` | stored risk scores with the values each one used, its category and its light |
| `ranges --param loinc=…` | guideline range and optimal band for one LOINC code, with the source |
| `risk --param risk=…` | one health risk: its scores and the markers guidelines name, with the latest value of each |
| `omop` | OMOP CDM measurements |
| `stats` | node counts per label |

Example:

```text
$ python -m health_graph query --db health.rl trend --param loinc=4548-4
| date       | label | value | unit | printedRange | source             | verified | lab                 |
| 2026-03-12 | HbA1c | 5.9   | %    | 4,0 - 6,0    | lab-issued-digital | False    | Labor Beispielstadt |
| 2026-06-10 | HbA1c | 5.6   | %    | 4,0 - 6,0    | ocr-transcribed    | True     | Praxis Dr. Muster   |
| 2026-09-04 | HbA1c | 5.4   | %    | 4,0 - 6,0    | ocr-transcribed    | True     | Praxis Dr. Muster   |
```

## Printed lab names to LOINC (vector search)

Labs print one test under many names: *Cholesterin gesamt*, *Chol. ges.*, *Gesamtcholesterin*, *Total cholesterol*; *GPT (ALAT)*; *Kreatinin i.S.*; *LDL-Chol. (berechnet)*. A scanned value whose name is not recognised gets no LOINC code, and then none of the knowledge layer (ranges, risks, scores, studies) reaches it. [`health_graph/labnames.py`](../health_graph/labnames.py) keeps every name the graph knows for a code as a `LabName` node with an embedding, and finds the codes nearest to a new name with Relate's **vector index** (HNSW, cosine), offline:

```cypher
(:LabName {id, text, normalized, source, embedding})-[:NAMES]->(:LoincCode)
CREATE VECTOR INDEX lab_name_embedding IF NOT EXISTS FOR (n:LabName) ON (n.embedding)
  OPTIONS {indexConfig: {`vector.dimensions`: 256, `vector.similarity_function`: 'cosine'}};
CALL db.index.vector.queryNodes('lab_name_embedding', $candidates, $embedding) YIELD node, score
```

- **The embedding is not a language model**: hashed character trigrams. Lower case; ä ö ü ß µ γ to ae oe ue ss u g, other accents dropped; everything but a-z and 0-9 becomes a space; each word `w` becomes `" w "` and gives its trigrams; each trigram's 32-bit FNV-1a hash modulo 256 is a bucket that counts it; the vector is L2-normalised and rounded to 6 decimals. No download, no network, the same vector on every machine, and a Swift, Kotlin or C# port needs only `embed()` (tests/test_labnames.py pins the numbers it must reproduce). Trigrams survive abbreviation, word order, hyphens and specimen notes, which is what printed lab names vary in; they do not know that *GPT* and *ALT* are the same enzyme, so those synonyms come from the vocabulary.
- **The names** (`python -m health_graph knowledge` writes them, after the knowledge layer; idempotent, run it again after an import brings new printed names): German and English names as labs print them, after Klarbefund's Android `AnalyteDictionary.kt` (`source: curated`); the LOINC long names from tx.fhir.org without the property and the shared blood specimen (`loinc`); the anamnesis groups in English and German (`anamnesis`, `anamnesis-de`); and every coded value's printed `display` in the store (`observation`). A name is linked only to a `LoincCode` the graph already has (`MATCH`, not `MERGE`): this maps names, it never invents a code. 259 names on the sample graph.
- **The score** is the plain cosine of the two trigram vectors, `2 * score - 1` of Relate's rebounded score (0 = nothing in common, 1 = the same trigrams). From 0.6 a match is *confident*; below it is shown with `?` and the command exits 1. Either way it is a suggestion for the person to confirm, never a code set on its own.
- **The unit**: a name maps to the code for the unit it is usually printed in (mg/dL, %). `--unit mmol/L` follows the `ReferenceRange` table to the code of the same `analyteKey` in that unit (LDL in mmol/L is 22748-8, not 2089-1).
- **One query, the graph around the code**: each match also says how many reference ranges apply to the code, which health risks it marks, and how many of the person's values already carry it.

```text
$ python -m health_graph match-name --db examples/health-graph/health.rl -k 3 "Chol. ges."
'Chol. ges.' (normalized 'chol ges'), confident from 0.6:
| loinc  | score   | nearest name | display                                             | ranges | risks                    | your values |
| 2093-3 | 0.717   | Gesamt-Chol. | Cholesterol [Mass/volume] in Serum or Plasma        | 1      | cardiovascular           | 1           |
| 2085-9 | 0.571 ? | HDL-Chol.    | Cholesterol in HDL [Mass/volume] in Serum or Plasma | 2      | cardiovascular, diabetes | 1           |
| 2089-1 | 0.571 ? | LDL-Chol.    | Cholesterol in LDL [Mass/volume] in Serum or Plasma | 1      | cardiovascular           | 3           |

$ python -m health_graph match-name --db examples/health-graph/health.rl -k 2 "LDL-Chol. (berechnet)"
| 13457-7 | 0.866 | LDL berechnet | Cholesterol in LDL [Mass/volume] in Serum or Plasma by calculation | 0 | cardiovascular | 0 |
| 2089-1  | 0.661 | LDL-Chol.     | Cholesterol in LDL [Mass/volume] in Serum or Plasma                | 1 | cardiovascular | 3 |

$ python -m health_graph match-name --db examples/health-graph/health.rl -k 2 "Kreatinin i.S."
| 2160-0  | 0.905 | Kreatinin        | Creatinine [Mass/volume] in Serum or Plasma | 2 | kidney | 1 |
| 14683-7 | 0.778 | Kreatinin (Urin) | Creatinine [Moles/volume] in Urine          | 0 |        | 1 |

$ python -m health_graph match-name --db examples/health-graph/health.rl -k 1 "Steuerberater"
| 3084-1 | 0.372 ? | Urate | Urate [Mass/volume] in Serum or Plasma | 1 | | 0 |     (exit 1: nothing confident)
```

`--json` prints the same as JSON; `labnames.match(conn, name, k, unit)` is the Python API. The tests map 26 German and English variants none of which is in the vocabulary as written (*Chol. ges.*, *Gesamtcholesterin i.S.*, *LDL-Chol. (berechnet)*, *HbA1c (IFCC)*, *Kreatinin im Spontanurin*, *GFR, geschätzt (CKD-EPI)*, *ALAT/GPT*, *GOT/ASAT*, *25-OH-Vitamin D3*, *Apolipoprotein B100*, *Lipoprotein(a)* …) to the right code first, check that unrelated words stay below 0.6, and that the index gives the same best code as an exact `vector.similarity.cosine` scan over every `LabName`.

Without the Python embedding, a read-only Cypher client can still use the index from a name the graph already knows, for example the names nearest to *Gesamtcholesterin* (on the sample graph):

```cypher
MATCH (q:LabName {normalized: 'gesamtcholesterin'})
CALL db.index.vector.queryNodes('lab_name_embedding', 6, q.embedding) YIELD node, score
MATCH (node)-[:NAMES]->(lc:LoincCode)
RETURN node.text AS name, node.source AS source, lc.code AS loinc, round(2 * score - 1, 3) AS cosine
```

```text
| name               | source  | loinc  | cosine |
| Gesamtcholesterin  | curated | 2093-3 | 1.0    |
| Cholesterin gesamt | curated | 2093-3 | 0.895  |
| Gesamt-Cholesterin | curated | 2093-3 | 0.895  |
| Cholesterin        | curated | 2093-3 | 0.761  |
| LDL-Cholesterin    | curated | 2089-1 | 0.674  |
| HDL-Cholesterin    | curated | 2085-9 | 0.674  |
```

The lab names live in the Python knowledge step only: `schema.cypher`, `knowledge.py` and the named queries, which the Swift, C# and Kotlin libraries are generated from, are unchanged, so the iPhone, Mac, Windows and Android graphs do not have `LabName` nodes yet, and Klarbefund for Mac's MCP server does not offer the match as a tool.

## Ask the graph from Claude Code (MCP)

`.mcp.json` also registers **`health-graph`**, a read-only Relate MCP server on `./health.rl` (tools `read_cypher`, `get_schema`). Build the store first with the import command above, then approve the server in `claude`. On a store built with `knowledge`, `read_cypher` can run the `LabName` neighbour query above; for a new printed name Claude Code runs `python -m health_graph match-name --db health.rl "<name>"`, which opens the store read-only.

## Test data

[`fixtures/fhir/`](../fixtures/fhir/) holds **synthetic data only**: the golden bundle from Klarbefund's own test fixtures (`example-patient`, "Praxis Dr. Muster") plus two reports derived from it by [`fixtures/make_synthetic.py`](../fixtures/make_synthetic.py) to give a time series; each derived value's `sourceLine` prints its own value. **Never put real health data in this repo.**

The sample graph [`examples/health-graph/health.rl`](../examples/health-graph/health.rl) is rebuilt with `.venv/bin/python scripts/build_sample.py`: the three reports, then [`fixtures/sample/2026-09-04-praxis-muster.json`](../fixtures/sample/) (also written by `make_synthetic.py`: the 2026-09-04 report with the values a check-up at that practice prints, total and HDL cholesterol, triglycerides, fasting glucose, creatinine, AST, ALT, platelets, urine albumin and creatinine, blood pressure, and the synthetic person's year of birth 1972 and sex), the 16 Apple Health weekly means, `knowledge` (with the lab names) and `scores`, so all six risk scores are stored with `FROM` links to the exact values they used. The tests read `fixtures/fhir/` only, so their counts stay as they are.

## Relate notes (learned this week)

- `SEARCH` must follow a `MATCH`: `MATCH (o:Observation) SEARCH o IN (FULLTEXT INDEX … FOR $q LIMIT n) SCORE AS score`.
- Conditional writes use `CALL (x) { WITH x WHERE … MERGE … }` subqueries (no APOC needed).
- `conn.autocommit = False` + `commit()`/`rollback()` makes each report import atomic.
- Constraints, `MERGE … ON CREATE SET`, `UNWIND` over a list of maps, `FOREACH`/`DETACH DELETE`, `left()` and `coalesce()` all work as in Neo4j.
