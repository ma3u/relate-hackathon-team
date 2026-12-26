# Klarbefund

The iPhone health-document scanner ([#186](https://github.com/ma3u/MinimumViableHealthDataspacev2/issues/186)).
Scan a paper lab report, get structured values with their provenance intact, keep
them encrypted on the device. What a person sees, screen by screen with
screenshots, is the [user guide](https://github.com/ma3u/MinimumViableHealthDataspacev2/blob/main/docs/klarbefund/user-guide.md); the long
form of this file is the [developer guide](https://github.com/ma3u/MinimumViableHealthDataspacev2/blob/main/docs/klarbefund/developer-guide.md).
This file is the command card.

The app moved here from `clients/ios` of the [EHDS Integration Hub](https://github.com/ma3u/MinimumViableHealthDataspacev2)
in December 2026, with its history. In this folder, a bare `#186`, an `ADR-...`,
`docs/...`, `services/...` and `ui/...` name an issue or a file of the hub.

```bash
brew install xcodegen          # once
swift test                     # the parser and provenance model
swift run AnalyteParity        # generated table agrees with its TypeScript source
swift run IconGen              # re-render the app icon
Scripts/generate-project.sh && open MeinBefund.xcodeproj
```

Simulator build from the command line, note the **ad-hoc signature**, without
which every Keychain call fails with `-34018` and the store cannot create its key:

```bash
xcodebuild -project MeinBefund.xcodeproj -scheme MeinBefund \
  -sdk iphonesimulator -destination 'platform=iOS Simulator,name=iPhone 17 Pro' \
  CODE_SIGN_IDENTITY="-" CODE_SIGNING_REQUIRED=YES build
```

Onto a connected iPhone: `Scripts/install-device.sh`. The generated project
carries no signing team, so a plain `xcodebuild` for a device fails; the script
supplies one from `TEAM_ID` or from the keychain, and installs what it built.

TestFlight and App Store: `Scripts/archive-and-upload.sh`, see its header for the
four things that must exist in your Apple Developer account first.

## What it is, and two variants

Klarbefund is a person's own compilation of their lab values for a short appointment
with their family doctor. It is not a medical device, and the app, the PDF for the
doctor and the App Store text say so.

| | App Store | TestFlight (`--testflight`) and Debug |
| --- | --- | --- |
| `MB_TEST_FEATURES` in `project.yml` | empty | `EHDS_HUB RISK_OVERVIEW` |
| Connect to EHDS, with App Attest | not in the app | yes, off until switched on |
| 3D graph with the risk overview | not in the app | yes |
| Anamnesis, doctor's letter, analyses and their sync with the Mac | not in the app | yes |

"Not in the app" means not compiled: no code, no page, no text, no entitlement. App
Review Guideline 2.5.19 allows nothing hidden or dormant, in the binary either.
`Scripts/check-store-build.sh` looks into the finished app and runs before every App
Store upload. What stays is the health graph's library with its whole knowledge layer
(`swift/Sources/HealthGraph`), which an App Store build links but never loads into the
graph. The operator's own analysis service (`HOSTED_SERVICE`) is in Debug builds only.

## Static analysis

```bash
Scripts/codeql-swift.sh       # CodeQL on the app (and Shared), before a push
```

CodeQL needs a real build to see Swift, so on GitHub it runs weekly, by hand,
and on a pull request only when the workflow, the script or the root
`Package.swift` changes ([`codeql-swift.yml`](../../.github/workflows/codeql-swift.yml)). The
script runs the same suite with the same build here and exits 1 on any finding
not listed, with its reason, in `Scripts/codeql-accepted.txt`. It needs
`brew install --cask codeql`, and skips on macOS 27, where CodeQL cannot trace
a build.

## Two test suites, and what each is for

```bash
swift test                    # what the app computes
Scripts/run-ui-tests.sh       # what it shows, and what a tap does
MB_TEST_FEATURES= MB_HOSTED_SERVICE= Scripts/run-ui-tests.sh   # the App Store variant
```

The unit suite is the larger one and catches the things that can be reasoned
about: a unit that picks the wrong code, a date read from the wrong line, an
export column in the wrong place.

Three of its tests ask how many rows of a page Apple's text recognition reads,
which differs between macOS versions. Xcode Cloud leaves them out. The unit test job of
[`ios.yml`](../../.github/workflows/ios.yml), started by hand, runs them in a step of their
own that does not block: on macOS 26 they
fail, because the recogniser returns no text for some results. Those rows are
reported as unread. That no value is read wrong is tested in the blocking step:
on what the runner's system reads (`neverWrong`), and on readings recorded on
macOS 26 and in the iOS 26.5 simulator (`RecordedReadingTests`). A new reading is
recorded with

```bash
RECORD_READINGS=/tmp/readings swift test --filter RecogniserRecordingTests
```

It caught none of the last several defects, because they were all on screen. A
card clipped at the chart's edge. A selection that forgot itself on the next
render, which looks exactly like a tap that never registered. `LOINC
Optional("2093-3")` on the one screen a person is asked to compare with their
own paper. A waist that could be typed and was then thrown away by the obvious
Save button. Each was obvious the moment the app was driven and invisible to
everything else.

## A sheet in an order the grammar does not read

`Tests/SharedTests/Fixtures/three-column-practice-sheet.pdf` is a practice
system's list of results as it is exported: `Parameter [Einheit] | Normwert |
date`, 22 results, and for the two lipids a range cell a dozen lines tall with
the name and the result at its middle. `three-column-practice-sheet-scan.pdf`
is the same page as a picture, turned by 0.7 degrees. Both are drawn by
`swift run SampleSheet <out.pdf> [--scan]`; the practice, the patient and every
value are invented. `SamplePracticeSheetTests` imports both the way the app
does, and `SheetLayoutTests` prints one panel in every column order (84
layouts) and expects the same values each time
([ADR-109](https://github.com/ma3u/MinimumViableHealthDataspacev2/blob/main/docs/ADRs/ADR-109-a-lab-table-is-read-by-its-columns.md)).
They are also the files to hand to someone who wants to try the import
without a report of their own. The same 22 results are a report of the
development dataset (`-MBDevData`, "Auftragsblatt, Praxis Dr. Beispiel"), so
what an import of the file reads can be held against a report already there.

`Tests/SharedTests/Fixtures/sample-reports/` holds five more layouts, each as
a PDF with its text, as a scan of it and with a `.truth.json` that says what
the page prints:

| File                 | Columns                                                         | What it is there for                                                                      |
| -------------------- | --------------------------------------------------------------- | ----------------------------------------------------------------------------------------- |
| `classic-lab-report` | Untersuchung, Ergebnis, flag, Einheit, Referenzbereich          | The layout most laboratories send: decimal commas, `+` and `-`, a result of `< 0,6`       |
| `unit-first-report`  | Analyt, Einheit, Referenzbereich, Wert                          | The result last, the flag in its cell, two names the dictionary does not know             |
| `cumulative-report`  | Parameter, Einheit, Referenzbereich, three dated result columns | Read for the newest date; a test not repeated then is reported, not filled from history   |
| `two-page-report`    | Parameter, Ergebnis, flag, Referenzbereich, Einheit             | Two pages with the header printed again, `H` and `L`, counts in `Tsd/µl`, scan at 150 dpi |
| `english-report`     | Test, Result, Flag, Units, Reference Interval                   | Decimal points, SI units, four names with no English label in the dictionary              |

`swift run SampleSheet --all Tests/SharedTests/Fixtures/sample-reports` draws
them from [`Tools/SampleSheet/Sheets.swift`](Tools/SampleSheet/Sheets.swift);
a new layout is a list of columns and rows there. `SampleReportsTests` imports
every file the way the app does: a PDF with its text must read whole, a scan
must not yield a value the page does not print, and a row a scan could not
read must be in the list the person is shown. How many rows a scan reads is
the recogniser's doing, so it has a floor and not a number. A cell the
recogniser did not return, a name or a unit, is read a second time from a
crop of the picture (`SecondLookTests`); since then the practice sheet reads
22 of 22 as a scan and the five layouts 121 of 131; the ten that are not
exact had the right value, unit and code and a range the recogniser cut,
`74-9ął` for `74 - 99`. Such a range gives no limits, and its cell is read a
second time; the reading is kept only when it completes the first (ADR-109
decision 10). Since then the five layouts read 131 of 131 on macOS 27.2. macOS
27.3 returned nothing for four range cells of the classic layout. An empty range
cell is therefore read again too, but only where the table recognition saw a
range, and the range is kept only when both readings agree. Otherwise the row is
in the list of what was not read, with its name and the range (2026-12-25: 129 of
131 on macOS 27.3, 123 in the iOS 26.5 simulator, no value wrong).

A page is read whole and in two halves, because the recogniser leaves out
stretches of the result column of a full page: on macOS 27.3 nine results of
the practice sheet at 150 dpi, names and ranges beside them read. The halves
are kept when they code more values, account for no fewer rows and give no test
another result (`PageInHalvesTests`). Since then the practice sheet, straight and
as a scan, reads 22 of 22 at 150, 200 and 300 dpi (2026-12-26, macOS 27.3 and
the iOS 26.5 simulator). At 100 dpi rows are still missing or uncoded. The test also
fails when the folder holds a PDF the tool did not draw, which is what keeps
a real report out of it.

The five are also reports of the development dataset (`-MBDevData`, ids D023
to D027), each under its printed date with the values of its truth file, the
cumulative one with its newest column. So an import of one of the files can
be held against a report that is already there. Six names of these sheets
were in the unmatched list until 2026-12-09 (fT3, fT4, the English Sodium,
Potassium, Creatinine and Cholesterol); the dictionary codes them now.

## A test database

```bash
xcrun simctl launch <udid> red.mabu.meinbefund -MBDevData
```

`-MBDemoSeed` carries two reports, which is enough for a screenshot and not
enough to work on. `-MBDevData` carries seven, across three years and four
sources: two practice printouts, two laboratory documents, a study centre, and
two readings from a body-composition scale. Enough that a trend has shape, the
unmatched list has something in it, the profile has a body measurement to read
back, and every report has pages to open.

It is built, not stored. A row states the label, the value, the unit and the
range the laboratory printed, and `Analytes.lookup` codes it exactly as it
codes a scan. So no code in the dataset can be wrong, a row the dictionary
cannot code lands in the unmatched list of its own accord, and the dataset
follows the dictionary when the dictionary changes. The pages are drawn by
`SyntheticSheet`, the same renderer the tests read.

Every laboratory in it is invented and every value is made up. A real report
lives outside this repository, always.

So `Tests/UITests/` drives it. Every test launches with `-MBDemoSeed`, so the
data is two fictional reports held in memory and no real report is ever
involved. `-MBShot <screen>` opens a screen directly, which keeps a test about
what it checks rather than about how to get there.

## What works today

Scan (VisionKit) → on-device OCR (two Vision passes reconciled, German + English,
language correction **off** because "correcting" `Lp(a)` or a decimal comma is
actively harmful) → column roles inferred per table → parse → LOINC coding →
the sheet's own date and details read → review, with the lab date confirmed →
encrypted save of the values, the recognised text, the pages as a PDF and the
scan's diagnostics → list → export as a PDF with the original pages appended
plus a FHIR R4 bundle → on-device or cloud explanation on explicit consent.

Not yet: trends over time on screen.

## Three kinds of document

A **lab sheet**, scanned or imported, which is the main path.

A **body-composition scale's screen**, photographed in a gym. That is a
dashboard, not a report: a metric's name, the current value in large type, the
day it was measured, and a twelve-month chart. It has its own reader, tried
only when the ordinary parse finds nothing, and it deliberately reads only the
headline value. The chart's labelled points are real measurements whose dates
the screen does not give, and a value carrying a date we inferred is worse than
a value we did not take. The device's own verdict badges (`Niedrig`, `Normal`)
are ignored too: those are the manufacturer's bands, not a guideline's.

Cards photographed in one go can carry two measurement days, because a scale
updates its metrics at different times, so they become one report per day.
Provenance is `self-tracked`, which the enum defines as a value from a consumer
device.

## Two ways in

**Scan** (VisionKit) for paper, which is the starting condition for most
people. **Import** for a file they already have: a laboratory's PDF, a portal
download, a photograph in the library.

The document decides what its values are worth. A PDF carrying the
laboratory's own text layer is `lab-issued-digital`, so its Observations are
`final`; anything that has to go through the recogniser is `ocr-transcribed`
and `preliminary`. The test is on the file, never its extension, and it is
strict on purpose: marking a transcription `final` is the failure that matters.

The same `LabImport` runs on the phone and on a Mac, so a layout can be
debugged without a device:

```bash
swift run LabFile ~/Downloads/befund.pdf            # labels, codes, reasons
swift run LabFile ~/Downloads/befund.pdf --values   # with the numbers
```

It prints the provenance it decided, the laboratory and date it read, and every
row as coded, unmatched or unread. `--rows` adds what the recogniser produced:
the inferred column layout and each table row, or the reading order when no
table was found, which is the difference between "the recogniser lost the
column" and "the parser read the wrong one". Values are withheld unless asked for, so the
default output can be pasted into an issue. Like the replay tool it refuses a
path inside this repository, because a lab report is health data (rule 1 below).

## Testing on a real report

The store is sealed under a key that never leaves the phone, so a container
download yields ciphertext. The way to get evidence off the device is the
app's own **Export diagnostics** (menu, or per report), which asks for
confirmation in words and hands a zip to the share sheet ([ADR-038](https://github.com/ma3u/MinimumViableHealthDataspacev2/blob/main/docs/ADRs/ADR-038-scan-retained-diagnostics-export.md)):

```
klarbefund-diagnostics-2026-09-19/
  about.json                 build, device, dictionary size, counts
  log.txt                    this session's log lines, counts and codes only
  <title>-<id8>/
    report.json              the stored record: values, metadata, page text
    diagnostics.json         both Vision passes, the reconciled rows, the layout
    scan.pdf                 the pages as scanned
```

AirDrop it to the Mac, unzip it **outside this repository** (rule 1 below), and
replay it with the current parser and dictionary. With the phone on USB and a
Debug build installed, `Scripts/pull-diagnostics.sh` does the export and the
unzip in one go: it launches the app with `-MBExportDiagnostics`, which builds
the archive into the app's own temporary directory, fetches it with
`devicectl`, unzips it under `~/Downloads`, and relaunches the app, which
deletes the archive on the phone. The argument is compiled out of a release
build, and that file is the one deliberate downgrade of file protection in the
app, because the paired Mac's file service cannot open a file under complete
protection at all (measured: the sealed store answers `EPERM`).

```bash
swift run ScanReplay ~/Downloads/klarbefund-diagnostics-2026-09-19        # every report
swift run ScanReplay ~/Downloads/klarbefund-diagnostics-2026-09-19 --ocr  # re-run Vision on scan.pdf
swift run ScanReplay ~/Downloads/klarbefund-diagnostics-2026-09-19 --truth  # accuracy against truth.json
```

`--truth` measures each replayed report against a hand-written `truth.json`
beside its `diagnostics.json` (format and pilot procedure in
[`docs/klarbefund/evidence.md`](https://github.com/ma3u/MinimumViableHealthDataspacev2/blob/main/docs/klarbefund/evidence.md)). It prints
which fields of which rows were wrong, never the values, and with `--json` only
the counts, which is the part that may be published.

The tool prints what the phone coded, what codes now, what is newly coded or
lost, and every row with its reason. A record written before diagnostics
existed has only `report.json`; for those it re-runs the refused rows through
the current parser and dictionary, which is less than a replay and enough to
grow the dictionary. Add an analyte to `analytes.ts`,
regenerate, replay, and see the real sheet's rows move from unmatched to coded
without scanning it again. It refuses a path inside `apps/ios/`.

## The self-test

Everything after the camera runs in the app target and therefore not in
`swift test`: the sealed store, the PDF of the pages, the environment record,
the export. Until there was a self-test, the only way to exercise that chain
was to scan a real lab report on a real phone, which means testing with a
person's health data and finding out afterwards what broke.

`-MBSelfTest` drives one synthetic report (invented values, a printed header
with dates and a laboratory) through the whole pipeline and asserts the result,
then logs each check:

```bash
xcrun simctl launch <device-udid> red.mabu.meinbefund -MBSelfTest
xcrun simctl spawn <device-udid> log show --last 2m \
  --predicate 'subsystem == "red.mabu.meinbefund"' --style compact
```

It writes to its own store directory, so it cannot touch real reports, and it
is compiled out of a release build. 27 checks: recognition and coding, a
citation per value, the lab date read from the header and preferred over the
receipt and issue dates, the pages as a PDF, the three sealed files decrypting,
the replay of the diagnostics record reproducing the extraction exactly, the
archive building, and the doctor export fitting the ePA's 25 MB with the
original pages appended.

The check that matters most is conservation: every measurement printed on the
sheet ends up coded, unmatched or unread. A row in none of the three is
indistinguishable from a row that was never printed, and that is exactly how an
HbA1c row went missing on iOS (see `docs/gotchas.md`, 2026-09-19).

Add `-MBShot detail` or `-MBShot scan` to open the saved report or its stored
pages, which is how the screenshots of a real stored scan are taken.

## Profile

Sex, date of birth and height, sealed in the store like a report rather than
kept in `UserDefaults`, where anything that can read the container could read
them. Each field is there because a published range needs it, and none of it
is part of the analysis request or any export but the OMOP `person` row, which
carries the year of birth the CDM asks for and not the day it does not.

Waist, weight and visceral fat area are entered there too and become an
ordinary report with `self-tracked` provenance, so they join the timeline and
the exports through the same path as a laboratory's values. Visceral fat is an
**area** in cm², as a body-composition device reports it; a consumer scale's
rating from 1 to 59 is a different quantity with no LOINC code, and is refused
rather than stored as if it were the same thing.

## Anamnesis, doctor's letter and analyses

TestFlight variant only (`RISK_OVERVIEW`), because they score questionnaires and relate values to health risks. The screens
work on the graph on this iPhone and share their logic with Klarbefund for Mac (`AnamnesisForm`, `DoctorLetter` in the
HealthGraph package). The letter is built on the phone and leaves it only through the share sheet or a printer.

The answers and assessments themselves are kept in `entries.sealed`, sealed like a report; the graph is rebuilt from them.
They are part of the backup (its header then says version 2, so an older app asks for an update) and of the data export.
With **Sync anamnesis and analyses** they are exchanged with the paired Mac: see
[KLARBEFUND.md](../../docs/KLARBEFUND.md#anamnesis-and-analyses-in-both-directions).

## Reference values and trends

The app shows two things beside your own numbers, and both are deliberately
limited ([ADR-039](https://github.com/ma3u/MinimumViableHealthDataspacev2/blob/main/docs/ADRs/ADR-039-published-reference-ranges.md)).

**Reference values** quotes published thresholds: a `guideline` column, what
the body states for adults, and an `optimal` column, the lowest-risk band the
same source names. Every one carries its source and a link, and an analyte with
no citable source is simply absent. That is the difference from the longevity
tables this was modelled on, which give numbers nobody can check.

**Trends** plots one analyte, in one unit, across every report. Each kind of
evidence has its own shape (`SourceKind.markShape`): a circle for a
laboratory's own file, a diamond for a value read from a photo, a triangle for
one entered or taken from a device, with a legend in words under every chart
that mixes them (#186 criterion 2). The range your laboratory printed is named
under each series, as printed, alongside the published band.

Wearable trends (#186 criterion 3, `Shared/Wearables.swift`) are read from
HealthKit, read only, when the person taps **Show trends from Apple Health**.
They are weekly means on their own charts in a section of their own, grey and
dashed, with no range and none of the lab shapes, and with the report days
ruled in so the two can be read against each other. They are never a
`CodedLabValue`, never stored and never exported. Under `-MBDemoSeed` a
fictional series replaces HealthKit.

Three things make a chart answerable rather than decorative. Only seventeen
analytes have a citable published band, so for all the others the band drawn is
**the range your own laboratory printed**, in its own colour and named as such
in the footer: it describes the assay you were actually measured with, and it
is a range rather than nothing. Under the chart every point is listed with the
day it was measured, whether it came from a laboratory's document, a photograph
or a device, and the report it belongs to; tapping one opens that report. And
each series states in a sentence **what the measurement is** — a definition of
the test, generated from the dictionary in English and German, never a reading
of the person's own value.

Colour marks the bands: green for the optimal band, amber outside it, orange
outside the guideline range. It never appears alone, always beside the same
statement in words and a distinct symbol, and there is no red and no pass or
fail. Neither screen says normal or abnormal, scores anything, or advises. A value is
`withinOptimal`, `outsideOptimal`, `outsideGuideline` or `noRange`, which is a
comparison to a published number and not a finding. Interpretation is the IVDR
line that section 5 of #186 draws, and staying on this side of it is a product
decision, not an oversight.

The table is generated from `services/epa-ingest/src/reference-ranges.ts` by
the same command as the analyte dictionary, and the generator refuses to emit a
range whose analyte the dictionary does not know or whose unit that analyte is
not defined in.

## When LOINC has no code

A bioimpedance scale prints visceral fat as a mass in kilograms. LOINC codes
visceral fat as an **area** and has no term for the mass, and the two are not
convertible. Putting the area code on a mass would be a wrong code on a real
measurement, so the dictionary carries such a quantity with its unit and no
code at all, plus a required reason saying why.

This is meant to stay rare, and a test asserts the whole set: visceral fat in
kilograms, and the extracellular-to-total body water ratio, both checked
against LOINC before being added. The absence travels rather than being
swallowed. FHIR gets a CodeableConcept with text and a `data-absent-reason`
extension. OMOP puts the printed label in `measurement_source_value`, which is
what that column means. The prompt sent to a model states no code rather than
an empty one.

The unit still decides, as everywhere else: the same label in cm² codes to
`73707-2`, and in kg does not.

The gut microbiome is the one large exception, and it is uncoded for a
different reason: LOINC names tests, not organisms, so the share of
_Akkermansia muciniphila_ in a stool sample has no LOINC code and never will.
What names an organism is NCBI Taxonomy, so every organism in the dictionary
carries its NCBI Taxonomy id, each one checked against NCBI's own API. The id
survives the renamings taxonomy goes through: the sheet prints _Firmicutes_,
NCBI now calls the phylum _Bacillota_, and id 1239 is both, so the table keeps
the printed name as the label and records NCBI's current name beside the id.
The report screen prints `NCBI Taxonomy 239935` where a coded value prints its
LOINC code. In FHIR the share stays a text-only code with the reason attached,
and the organism is a component of the observation: LOINC `41852-5`
"Microorganism or agent identified in Specimen" as the component's code and
the taxon as its value. A functional share such as butyrate production is not
an organism and carries no id.

## Exports

| Action                     | For             | Contents                                                                |
| -------------------------- | --------------- | ----------------------------------------------------------------------- |
| Share for my doctor        | a practice      | PDF summary with the original pages appended, plus a FHIR R4 bundle     |
| Export for research (OMOP) | analytics       | OMOP CDM v5.4 `measurement.csv`, `person.csv`, `observation_period.csv` |
| Export diagnostics         | this repository | the record, both Vision passes, the pages, the session log              |

The OMOP tables carry `measurement_concept_id = 0` throughout, deliberately.
Mapping LOINC to an OMOP concept needs the Athena vocabulary, which is not on a
phone, and inventing an id would put a wrong identifier on a real measurement.
OMOP's convention for that is concept id 0 with the original code in
`measurement_source_value`, which is exactly what `neo4j/fhir-to-omop-transform.cypher`
already does. Mapping belongs where the vocabulary is; doing it twice is how
two mappings drift apart.

`range_low` and `range_high` carry the range **your laboratory printed**, which
is what those columns mean in the CDM.

The printed range is kept verbatim in `RawLabValue.referenceText` (#186
criterion 4) beside the low and high read from it, and travels as
`referenceRange.text` in the FHIR bundle. A range with no number in it
(`Erw. unter 0,5`) survives only there, and FHIR's rng-2 allows a range that is
text alone. `services/epa-ingest` does the same, and the golden bundle pins
both writers to it.

## Backup and restore

Menu > Backup and restore writes one file with every report, its scanned pages and
diagnostics, the profile and the consents (`Shared/BackupFile.swift`, the layout is in
its header). The key is PBKDF2-HMAC-SHA256 of the person's password, 600,000 rounds,
and each entry is sealed with AES-256-GCM, bound to its place in the file. A restore
checks the whole file first, adds what is missing and changes nothing that is there.

App Review Guideline 5.1.3(ii) forbids an app to store personal health information in
iCloud. So the app uploads nothing, the person chooses the place, and a file saved to
iCloud Drive is removed again. The store itself stays out of iCloud Backup.

## Connect to EHDS

A test feature: only a build made with `Scripts/archive-and-upload.sh --testflight`
has it, and a tester switches it on under Analysis provider. Without the option the
code is not compiled (`HubFeature.swift`), so submit only such a build to App Review.
A Debug build has it.

#473, [ADR-049](https://github.com/ma3u/MinimumViableHealthDataspacev2/blob/main/docs/ADRs/ADR-049-klarbefund-connects-by-device-grant.md). The
patient screen starts an OAuth 2.0 device grant for the public Keycloak client
`klarbefund-app` and shows it as a QR code carrying a `klarbefund://connect`
link; the app polls Keycloak for the token and registers with the hub.

- `Shared/EHDSConnect.swift`: the link (refused unless its hub and issuer are on
  `TrustedHub.production`, plus `.development` in a debug build), the poller
  (`authorization_pending`, `slow_down`, `access_denied`, `expired_token`), and
  the record Bundle. `EHDSConnectTests` covers each.
- `EHDSConnection.swift`: tokens and a device id in the Keychain as
  `ThisDeviceOnly`, refresh, register, record, disconnect (which also revokes
  the refresh token at Keycloak). A bad link arriving while connected becomes
  a notice and never drops the connection.
- `ConnectView.swift`: the sheet, VisionKit's `DataScannerViewController` for QR
  codes only (no new permission), a paste field, and "is this your account?".
- `ConnectUITests` run against `DemoEHDSTransport` under `-MBDemoSeed`;
  `LiveConnectUITests` runs against a real hub when given a fresh link
  (`docs/knowledge/runbooks/klarbefund-connect.md`).

## Consents

`Shared/Consents.swift` keeps three decisions apart (#186 criterion 6): the
study consent, the ePA objection and a registry consent. The ledger is
append-only and its one mutation, `record`, takes one kind, so no code path can
change two at once; `ConsentsTests` and `ConsentsUITests` check that from both
ends. The app records and transmits nothing. The research export asks once
when no registry consent is recorded, and the doctor export reminds the person
of a recorded ePA objection.

## Reading a report again

A report keeps its pages, so it can be read again after the parser improves:
the action is on the report itself. Two rules make that safe rather than
destructive. A re-read reproduces the resolution the pages were first
recognised at, because rasterising a stored PDF at a fixed density upsamples a
phone photograph and reads worse. And a re-read that finds fewer values than
are stored is discarded, never saved over the better reading.

## Store layout

Three sealed files per report under `Application Support/Reports`, each
AES-GCM under the same Keychain key, complete file protection, excluded from
backup:

```
<id>.sealed         the record (LabReport)
<id>.scan.sealed    the pages as one PDF
<id>.diag.sealed    the scan's diagnostics (ScanDiagnostics)
profile.sealed      sex, date of birth, height (Profile)
consents.sealed     the three consent decisions (ConsentLedger)
entries.sealed      the anamnesis answers and assessments ([HealthEntry])
```

Records written before a field existed still decode; every later field is
optional or defaulted.

## What the app shares with the hub

The app and [`services/epa-ingest`](https://github.com/ma3u/MinimumViableHealthDataspacev2/tree/main/services/epa-ingest) do the same job on
different devices: paper → structured, provenance-stamped FHIR. They share the
analyte dictionary, the parsing rules, the provenance model and the export
format. The failure mode worth designing against is **two divergent analyte
dictionaries**: an iPhone codes Lp(a) one way and the hub another, and nobody
notices until a value reaches a doctor.

So each shared table has one source, TypeScript in the hub, and is generated
there: `Analytes.generated.swift` and `ReferenceRanges.generated.swift`
(`services/epa-ingest`), `PromptText.generated.swift`
(`services/claude-federation`) and the golden FHIR bundles both writers are
tested against. This folder holds copies, at the hub commit in
[`Scripts/hub-files.json`](Scripts/hub-files.json):

```bash
Scripts/sync_from_hub.py --check            # the copies are the pinned commit's (CI)
Scripts/sync_from_hub.py --check --latest   # and the hub has nothing newer (every upload)
Scripts/sync_from_hub.py --update           # take the hub's current files
```

Do not hand-edit a copy. Add an analyte to `analytes.ts` in the hub, run
`npm run generate:swift` there, merge, then `--update` here.

## Layout

```
apps/ios/
  project.yml                    XcodeGen spec; after a change run Scripts/generate-project.sh
                                 and commit the .xcodeproj, which Xcode Cloud reads
  Package.swift                  SwiftPM: Shared + the tools + tests
  Sources/
    Shared/                      parser, provenance model, generated analyte table
      Analytes.generated.swift   GENERATED from analytes.ts, do not edit
    MeinBefund/                  the app
      Assets.xcassets/           GENERATED by IconGen
  Tools/
    AnalyteParity/               generated table behaves like its source
    ScanReplay/                  replays a diagnostics export on a Mac
    LabFile/                     imports a PDF or image on a Mac, as the app would
    SampleSheet/                 draws the synthetic reports the tests import (PDF, scan, truth file)
    IconGen/                     draws the app icon with CoreGraphics
  Tests/SharedTests/             parser and provenance tests
  Scripts/sync_from_hub.py       the files generated in the hub
  Scripts/generate_sbom.py       writes sbom/klarbefund-ios.cdx.json
  Scripts/archive-and-upload.sh  archive → App Store Connect → TestFlight
```

The icon is drawn in code rather than shipped as a binary blob, so it is
reviewable in a diff and regenerates at any size: a document whose printed lines
resolve into one rising trend. The upward line is the passage of time, not a
"good result", this app reports, it does not judge.

## Two rules that are not negotiable here

1. **No health data in this directory, ever.** No lab reports, no scans, no
   exported HealthKit archives, no screenshots containing real values, not even
   temporarily, not even gitignored. Test fixtures are synthetic, the way
   `services/epa-ingest/__tests__/fixtures/` already is.
2. **No real organisation in demo content.** The hub's `CLAUDE.md` forbids it outside the
   `NEXT_PUBLIC_DEMO_TK` flag, and names Charité explicitly. The study this app
   is built for is real; the demo centre is fictional.

## CI

[`ios.yml`](../../.github/workflows/ios.yml) runs when this folder, the
HealthGraph library or the 3D page changes, with the checks that need no Mac: the
files from the hub and the bill of materials.

[Xcode Cloud](https://developer.apple.com/xcode-cloud/) does the rest after a merge
to `main` that touches the app's code, on macOS 26: `ci_scripts/ci_post_clone.sh`
checks that every string is there in English and German and runs the analyte parity
and the unit tests, then the app is built. It reads the committed project. Results
are in Xcode's report navigator and in App Store Connect. The workflow itself is
kept at Apple, not in this repository. The same jobs in `ios.yml` start only by
hand, because GitHub often has no macOS runner.

Before you push, run them on your Mac, from the root of the repository:

```bash
scripts/test-mac.sh         # also the Swift packages and the Mac receiver
scripts/test-mac.sh --ui    # and the UI tests in the simulator
```

`scripts/test-mac.sh` ends with a list for the pull request.
