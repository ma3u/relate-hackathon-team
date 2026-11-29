import Foundation
import Relate
import Testing

@testable import HealthGraph

/// Port of tests/test_health_graph.py: same synthetic fixtures, same expectations,
/// so the Swift and Python graphs are interchangeable.
enum Fixtures {
  static let root = URL(fileURLWithPath: #filePath)
    .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
    .deletingLastPathComponent()
  static let fhirDir = root.appendingPathComponent("fixtures/fhir")
  static var bundles: [URL] {
    (try? FileManager.default.contentsOfDirectory(at: fhirDir, includingPropertiesForKeys: nil))?
      .filter { $0.pathExtension == "json" }.sorted { $0.path < $1.path } ?? []
  }
  static let golden = fhirDir.appendingPathComponent("2026-09-04-praxis-muster.json")
  static let wearables = root.appendingPathComponent("fixtures/apple-health-weekly.json")

  static func bundle(_ url: URL) throws -> JSONObject {
    try FHIR.loadBundle(Data(contentsOf: url))
  }

  static func tempStore() throws -> String {
    let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
    try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
    return dir.appendingPathComponent("health.rl").path
  }

  /// A store with the three synthetic reports and the OMOP transform.
  static func loadedStore() throws -> (HealthStore, String) {
    let path = try tempStore()
    let store = try HealthStore(path: path)
    try store.initSchema()
    for url in bundles { try store.importReport(FHIR.parseBundle(bundle(url))) }
    try store.omopTransform()
    return (store, path)
  }
}

@Suite("Parsing (no database)")
struct ParsingTests {
  @Test func goldenBundleMatchesHubContract() throws {
    let p = try FHIR.parseBundle(Fixtures.bundle(Fixtures.golden))
    #expect(p.patientId == "example-patient")
    #expect(p.reportId == "rpt-2026-09-04")
    #expect(p.observations.count == 7)
    #expect(p.observations[0]["resourceId"] == "example-patient-rpt-2026-09-04-1")
    let hba1c = try #require(p.observations.first { $0["code"] == "4548-4" })
    #expect(hba1c["valueQuantity"] == .float(5.4) && hba1c["unit"] == "%")
    #expect(hba1c["sourceKind"] == "ocr-transcribed")
    #expect(hba1c["verifiedByPatientAt"] == "2026-09-05T08:01:00Z")
  }

  @Test func unmappedValueKeepsReasonAndNoFakeCode() throws {
    let p = try FHIR.parseBundle(Fixtures.bundle(Fixtures.golden))
    let microbe = try #require(p.observations.first { $0["display"] == "Akkermansia muciniphila" })
    #expect(microbe["code"] == .null)
    #expect(microbe["unmappedReason"]?.stringValue?.contains("NCBI Taxonomy") == true)
    #expect(microbe["taxonCode"] == "239935")
    #expect(microbe["hubEligible"] == false)
  }

  @Test func hubEligibilityFollowsAppRecordRules() throws {
    let digital = try FHIR.parseBundle(Fixtures.bundle(Fixtures.bundles[0]))
    #expect(Set(digital.observations.compactMap { $0["status"]?.stringValue }) == ["final"])
    #expect(digital.hubReady == 0)
    #expect(try FHIR.parseBundle(Fixtures.bundle(Fixtures.golden)).hubReady == 6)
  }

  /// Without Bundle.identifier the id is a content hash, identical to Python's.
  @Test(arguments: [
    ("2026-03-12-labor-beispielstadt.json", "rpt-5ab49633f448"),
    ("2026-06-10-praxis-muster.json", "rpt-fc11d51dd45b"),
    ("2026-09-04-praxis-muster.json", "rpt-24dba7bd0575"),
  ])
  func fallbackReportIdMatchesPython(file: String, expected: String) throws {
    var b = try Fixtures.bundle(Fixtures.fhirDir.appendingPathComponent(file))
    b.removeValue(forKey: "identifier")
    #expect(try FHIR.parseBundle(b).reportId == expected)
  }

  @Test func headerReportIdWins() throws {
    let p = try FHIR.parseBundle(Fixtures.bundle(Fixtures.golden), reportId: "3f2a")
    #expect(p.reportId == "3f2a" && p.observations[0]["resourceId"] == "example-patient-3f2a-1")
  }

  @Test func rejectsBundleWithoutOnePatient() {
    #expect(throws: HealthGraphError.self) {
      try FHIR.parseBundle(["resourceType": "Bundle", "entry": [Any]()])
    }
  }

  /// LocalGraphExport.swift adds uncoded Observations: label, raw unit, reason.
  @Test func unmappedValueFromKlarbefundLocalExport() throws {
    var b = try Fixtures.bundle(Fixtures.golden)
    var entries = b["entry"] as! [Any]
    entries.append([
      "resource": [
        "resourceType": "Observation", "id": "unmapped-1", "status": "preliminary",
        "extension": [
          ["url": FHIR.ext + "source-kind", "valueCode": "ocr-transcribed"],
          ["url": FHIR.ext + "source-line", "valueString": "Zonulin  >48,2  ng/ml  < 55"],
        ],
        "code": [
          "text": "Zonulin",
          "extension": [
            [
              "url": FHIR.dataAbsent, "valueCode": "unknown",
              "_valueCode": [
                "extension": [
                  ["url": FHIR.rendered, "valueString": "Not coded: not in the analyte dictionary"]
                ]
              ],
            ]
          ],
        ],
        "effectiveDateTime": "2026-09-04",
        "valueQuantity": ["value": NSNumber(value: 48.2), "unit": "ng/ml", "comparator": ">"],
        "referenceRange": [["high": ["value": 55, "unit": "ng/ml"], "text": "< 55"]],
      ] as JSONObject
    ])
    b["entry"] = entries
    let p = try FHIR.parseBundle(b)
    let z = try #require(p.observations.last)
    #expect(z["code"] == .null && z["display"] == "Zonulin")
    #expect(z["unmappedReason"] == "Not coded: not in the analyte dictionary")
    #expect(z["valueQuantity"] == .float(48.2) && z["unit"] == "ng/ml" && z["comparator"] == ">")
    #expect(z["hubEligible"] == false)
    #expect(z["resourceId"]?.stringValue?.hasSuffix("-8") == true)
  }
}

@Suite("Apple Health weekly means")
struct WearableTests {
  @Test func fixtureIsAcceptedInFull() throws {
    let (rows, skipped) = FHIR.parseWearables(try Fixtures.bundle(Fixtures.wearables), patientId: "p")
    #expect(rows.count == 16 && skipped.isEmpty)
    #expect(rows.allSatisfy { $0["sourceKind"] == "device-weekly-mean" })
  }

  @Test func newMetricsAreAcceptedAndImplausibleRefused() {
    func obs(_ code: String, _ unit: String, _ value: Double, start: String = "2026-11-02",
      end: String = "2026-11-08", category: String = "vital-signs") -> Any {
      [
        "resource": [
          "resourceType": "Observation", "id": "w-\(code)", "status": "final",
          "category": [["coding": [["system": FHIR.observationCategory, "code": category]]]],
          "code": ["coding": [["system": FHIR.loinc, "code": code, "display": code]], "text": code],
          "effectivePeriod": ["start": start, "end": end],
          "valueQuantity": [
            "value": NSNumber(value: value), "unit": unit, "system": FHIR.ucum, "code": unit,
          ],
        ] as JSONObject
      ]
    }
    let bundle: JSONObject = [
      "resourceType": "Bundle",
      "entry": [
        obs("94122-9", "mL/min/kg", 42.3), obs("9279-1", "/min", 14.8), obs("59408-5", "%", 96.4),
        obs("41981-2", "kcal/d", 610, category: "activity"), obs("41982-0", "%", 18.2),
        obs("55411-3", "min/d", 31, category: "activity"),
        obs("93832-4", "h/d", 7.2, category: "activity"),
        obs("93831-6", "min/d", 64, category: "activity"),
        obs("93829-0", "min/d", 101, category: "activity"),
        obs("93830-8", "min/d", 270, category: "activity"),
        obs("59408-5", "%", 12.0, start: "2026-11-09", end: "2026-11-15"),
      ],
    ]
    let (rows, skipped) = FHIR.parseWearables(bundle, patientId: "p")
    #expect(rows.count == 10)
    #expect(skipped.map(\.reason) == ["the value is not plausible"])
  }

  @Test func refusesWrongUnitDuplicatesAndNonFinal() {
    func obs(_ id: String, status: String = "final", unit: String = "/min") -> Any {
      [
        "resource": [
          "resourceType": "Observation", "id": id, "status": status,
          "code": ["coding": [["system": FHIR.loinc, "code": "40443-4"]]],
          "effectivePeriod": ["start": "2026-11-02", "end": "2026-11-08"],
          "valueQuantity": ["value": 55, "system": FHIR.ucum, "code": unit],
        ] as JSONObject
      ]
    }
    let bundle: JSONObject = [
      "resourceType": "Bundle",
      "entry": [obs("a"), obs("b"), obs("c", status: "preliminary"), obs("d", unit: "bpm")],
    ]
    let (rows, skipped) = FHIR.parseWearables(bundle, patientId: "p")
    #expect(rows.count == 1)
    #expect(
      skipped.map(\.reason) == [
        "the same metric and week twice", "a device value is sent as final",
        "a number in /min (UCUM) is required",
      ])
  }
}

@Suite("Graph", .serialized)
struct GraphTests {
  func stats(_ store: HealthStore) throws -> [String: Int] {
    Dictionary(
      uniqueKeysWithValues: try store.run("stats").map {
        ($0["label"]?.stringValue ?? "", Int($0["n"]?.intValue ?? 0))
      })
  }

  @Test func counts() throws {
    let (store, _) = try Fixtures.loadedStore()
    let s = try stats(store)
    #expect(s["Observation"] == 21)
    #expect(s["DiagnosticReport"] == 3)
    #expect(s["LoincCode"] == 6)
    #expect(s["OMOPMeasurement"] == 18)
    #expect(s["Patient"] == 1 && s["OMOPPerson"] == 1)
  }

  @Test func reimportReplacesInsteadOfDuplicating() throws {
    let (store, _) = try Fixtures.loadedStore()
    try store.importReport(FHIR.parseBundle(Fixtures.bundle(Fixtures.golden)))
    try store.omopTransform()
    let s = try stats(store)
    #expect(s["Observation"] == 21 && s["OMOPMeasurement"] == 18)
  }

  @Test func trendIsOrderedWithProvenance() throws {
    let (store, _) = try Fixtures.loadedStore()
    let rows = try store.run("trend", ["loinc": "4548-4"])
    #expect(rows.map { $0["date"]?.plain } == ["2026-03-12", "2026-06-10", "2026-09-04"])
    #expect(rows.map { $0["value"]?.plain } == ["5.9", "5.6", "5.4"])
    #expect(rows.first?["source"] == "lab-issued-digital")
  }

  @Test func comparatorSurvives() throws {
    let (store, _) = try Fixtures.loadedStore()
    #expect(try store.run("trend", ["loinc": "2276-4"]).last?["value"] == "<10")
  }

  @Test func unmappedQuery() throws {
    let (store, _) = try Fixtures.loadedStore()
    let rows = try store.run("unmapped")
    #expect(rows.count == 3 && rows.allSatisfy { $0["ncbiTaxon"] == "239935" })
  }

  @Test func provenanceShowsOcrCorrection() throws {
    let (store, _) = try Fixtures.loadedStore()
    let rows = try store.run("provenance", ["resourceId": "example-patient-rpt-2026-09-04-7"])
    let row = try #require(rows.first)
    #expect(rows.count == 1)
    #expect(row["label"] == "Körpergewicht" && row["value"] == 80)
    #expect(row["correctedFrom"] == "Körpergewicht 30 kg")
    #expect(row["document"] == "laborbefund-2026-09-04.pdf")
  }

  @Test(arguments: [
    ("Ferritin", "Ferritin"), ("cholesterol", "LDL-Cholesterin"), ("weight", "Körpergewicht"),
    ("Körpergewicht", "Körpergewicht"),
  ])
  func fulltextSearch(term: String, label: String) throws {
    let (store, _) = try Fixtures.loadedStore()
    #expect(try store.run("search", ["q": .string(term)]).first?["label"] == .string(label))
  }

  @Test func omopUsesConceptZeroAndLoincSourceValue() throws {
    let (store, _) = try Fixtures.loadedStore()
    let rows = try store.run("omop")
    #expect(rows.count == 18)
    #expect(Set(rows.compactMap { $0["conceptId"]?.intValue }) == [0])
    #expect(
      Set(["4548-4", "2089-1"]).isSubset(of: Set(rows.compactMap { $0["loinc"]?.stringValue })))
  }

  @Test func wearablesMeetLabValuesOnOneLoincCode() throws {
    var (store, path) = try Fixtures.loadedStore()
    let (stored, skipped) = try store.receiveWearables(Fixtures.bundle(Fixtures.wearables))
    #expect(stored == 16 && skipped.isEmpty)
    // sending again replaces the weekly means
    #expect(try store.receiveWearables(Fixtures.bundle(Fixtures.wearables)).stored == 16)
    store = try HealthStore(path: Fixtures.tempStore())  // release the writer
    let reader = try HealthStore(path: path, readOnly: true)
    let weight = try reader.connection.query(
      """
      MATCH (o:Observation)-[:CODED_BY]->(:LoincCode {code: '29463-7'})
      RETURN o.sourceKind AS kind, count(*) AS n ORDER BY kind
      """
    ).records
    // weight from paper, from the lab's digital report and from Apple Health: one LoincCode
    // (same counts as the Python implementation)
    #expect(
      weight.map { $0["kind"]?.plain ?? "" } == [
        "device-weekly-mean", "lab-issued-digital", "ocr-transcribed",
      ])
    #expect(weight.map { $0["n"]?.intValue ?? 0 } == [4, 1, 2])
    #expect(try reader.count("Observation") == 21 + 16)
  }

  @Test func plainRowsForAppScreens() throws {
    let (store, _) = try Fixtures.loadedStore()
    let trend = try store.rows(query: "trend", ["loinc": "4548-4"])
    #expect(trend.map { $0["value"] } == ["5.9", "5.6", "5.4"])
    let n = try store.rows(cypher: "MATCH (o:Observation) WHERE o.code IS NULL RETURN count(o) AS n")
    #expect(n == [["n": "3"]])
  }

  @Test func readOnlyNeverCreatesAStore() throws {
    let path = try Fixtures.tempStore()
    #expect(throws: (any Error).self) { try HealthStore(path: path, readOnly: true) }
    #expect(!FileManager.default.fileExists(atPath: path))
  }
}

@Suite("Same Cypher as the Python reference")
struct CypherParityTests {
  func python(_ file: String) throws -> String {
    try String(contentsOf: Fixtures.root.appendingPathComponent("health_graph/\(file)"), encoding: .utf8)
  }

  @Test func schemaAndOmopMatch() throws {
    #expect(HealthStore.statements(Cypher.schema) == HealthStore.statements(try python("schema.cypher")))
    #expect(HealthStore.statements(Cypher.omop) == HealthStore.statements(try python("omop.cypher")))
  }

  /// Every Swift statement and named query appears verbatim (modulo indentation) in the Python source.
  @Test func storeAndQueriesMatch() throws {
    func squash(_ s: String) -> String {
      s.split(whereSeparator: \.isWhitespace).joined(separator: " ")
    }
    let store = squash(try python("store.py"))
    for statement in [
      Cypher.deleteReport, Cypher.upsertReport, Cypher.upsertObservations, Cypher.unlinkSameMeasurements,
      Cypher.linkSameMeasurements, Cypher.replaceWearables, Cypher.upsertWearables,
    ] {
      #expect(store.contains(squash(statement)))
    }
    let queries = squash(try python("queries.py"))
    for (name, query) in Queries.all {
      #expect(queries.contains(squash(query.cypher)), "query \(name) drifted")
    }
  }
}

/// Port of the duplicate tests in tests/test_health_graph.py (Nov 12, 2026:
/// one sheet scanned twice, a value repeated on one report).
@Suite("Duplicates", .serialized)
struct DuplicateTests {
  static func observations(_ bundle: JSONObject) -> [JSONObject] {
    ((bundle["entry"] as? [JSONObject]) ?? []).compactMap { $0["resource"] as? JSONObject }
      .filter { $0["resourceType"] as? String == "Observation" }
  }

  /// The golden bundle as if the laboratory had sent its own digital file.
  static func asDigital(_ bundle: JSONObject) -> JSONObject {
    var bundle = bundle
    bundle["entry"] = ((bundle["entry"] as? [JSONObject]) ?? []).map { entry in
      var entry = entry
      guard var resource = entry["resource"] as? JSONObject,
        resource["resourceType"] as? String == "Observation"
      else { return entry }
      resource["extension"] = ((resource["extension"] as? [JSONObject]) ?? []).map { x in
        var x = x
        if (x["url"] as? String)?.hasSuffix("source-kind") == true { x["valueCode"] = "lab-issued-digital" }
        return x
      }
      entry["resource"] = resource
      return entry
    }
    return bundle
  }

  @Test func aValuePrintedTwiceOnOneReportIsOneValue() throws {
    var bundle = try Fixtures.bundle(Fixtures.golden)
    var again = Self.observations(bundle)[5]  // Akkermansia: overview table and detail section
    let firstId = again["id"] as? String
    again["id"] = "obs-6-again"
    bundle["entry"] = ((bundle["entry"] as? [JSONObject]) ?? []) + [["resource": again]]
    let parsed = try FHIR.parseBundle(bundle)
    #expect(parsed.observations.count == 7)
    let folded = parsed.observations.first { $0["fhirId"]?.stringValue == firstId }
    #expect(folded?["repeatedOnReport"]?.intValue == 2)
  }

  @Test func theSameReportTwiceCountsEachMeasurementOnce() throws {
    let (store, _) = try Fixtures.loadedStore()
    try store.importReport(FHIR.parseBundle(Self.asDigital(Fixtures.bundle(Fixtures.golden)), reportId: "rescan"))
    try store.omopTransform()
    let stats = Dictionary(
      uniqueKeysWithValues: try store.run("stats").map {
        ($0["label"]?.stringValue ?? "", Int($0["n"]?.intValue ?? 0))
      })
    #expect(stats["Observation"] == 28)  // nothing deleted
    #expect(stats["OMOPMeasurement"] == 18)  // but measured once
    let dups = try store.run("duplicates")
    #expect(dups.count == 7)
    #expect(Set(dups.compactMap { $0["keptSource"]?.stringValue }) == ["lab-issued-digital"])
    let trend = try store.run("trend", ["loinc": "4548-4"])
    #expect(trend.map { $0["date"]?.plain } == ["2026-03-12", "2026-06-10", "2026-09-04"])
    #expect(trend.last?["alsoInOtherReports"]?.intValue == 1)
    let hba1c = try store.run("analytes").first { $0["loinc"]?.stringValue == "4548-4" }
    #expect(hba1c?["n"]?.intValue == 3)
  }

  @Test func removingTheCopyRestoresTheFirst() throws {
    let (store, _) = try Fixtures.loadedStore()
    try store.importReport(FHIR.parseBundle(Self.asDigital(Fixtures.bundle(Fixtures.golden)), reportId: "rescan"))
    _ = try store.connection.query(Cypher.deleteReport, ["reportId": .string("rescan")])
    #expect(try store.linkSameMeasurements() == 0)
    try store.omopTransform()
    #expect(try store.run("duplicates").isEmpty)
  }
}

/// Port of the year-of-birth tests in tests/test_health_graph.py.
@Suite("Year of birth and sex", .serialized)
struct PatientAttributeTests {
  @Test func yearOfBirthAndSexReachPatientAndOmop() throws {
    var bundle = try Fixtures.bundle(Fixtures.golden)
    bundle["entry"] = ((bundle["entry"] as? [JSONObject]) ?? []).map { entry in
      guard var resource = entry["resource"] as? JSONObject, resource["resourceType"] as? String == "Patient"
      else { return entry }
      resource["birthDate"] = "1971-05-03"  // a full date is cut to the year
      resource["gender"] = "male"
      return ["resource": resource]
    }
    let parsed = try FHIR.parseBundle(bundle)
    #expect(parsed.patient == ["birthYear": .int(1971), "gender": .string("male")])
    let store = try HealthStore(path: Fixtures.tempStore())
    try store.initSchema()
    try store.importReport(parsed)
    try store.omopTransform()
    let p = try store.rows(cypher: "MATCH (p:Patient) RETURN p.birthYear AS y, p.gender AS g, p.birthDate AS d")
    #expect(p.first?["y"] == "1971" && p.first?["g"] == "male" && p.first?["d"] == "")
    let op = try store.rows(cypher: "MATCH (op:OMOPPerson) RETURN op.yearOfBirth AS y, op.genderConceptId AS g")
    #expect(op.first?["y"] == "1971" && op.first?["g"] == "8507")
  }

  @Test func withoutTheSwitchNothingAboutThePersonIsStored() throws {
    #expect(try FHIR.parseBundle(Fixtures.bundle(Fixtures.golden)).patient.isEmpty)
  }
}

@Suite("Knowledge layer", .serialized)
struct KnowledgeTests {
  /// Same counts as the Python seed: 6 risks, 6 scores, 55 marker links, 173 ranges,
  /// 67 studies (22 seeded with the risk links and newer views, 27 range sources, 6 German guidelines and
  /// 12 appraised studies), 10 risk links.
  @Test func seedsTheSameKnowledgeAsPython() throws {
    let store = try HealthStore(path: Fixtures.tempStore())
    try store.initSchema()
    try store.seedKnowledge()
    #expect(try store.count("HealthRisk") == 6)
    #expect(try store.count("RiskScore") == 6)
    #expect(try store.count("ReferenceRange") == 173)
    let markers = try store.rows(cypher: "MATCH (:LoincCode)-[k:MARKER_OF]->(:HealthRisk) RETURN count(k) AS n")
    #expect(markers.first?["n"] == "55")
    #expect(try store.count("Study") == 75)  // 22 risk links and newer views, 27 ranges, 19 guidelines and appraisals, 7 on LDL targets
    let links = try store.rows(cypher: "MATCH (:HealthRisk)-[k:RAISES_RISK_OF]->(:HealthRisk) RETURN count(k) AS n")
    #expect(links.first?["n"] == "10")
    let examines = try store.rows(cypher: "MATCH (:Study)-[k:EXAMINES]->(:LoincCode) RETURN count(k) AS n")
    #expect(examines.first?["n"] == "223")
    #expect(try store.count("ClinicalQuestion") == 5)
    // Every trial that randomised people to an LDL target bears on the question; none passes the gate.
    let bears = try store.rows(cypher: "MATCH (s:Study)-[:BEARS_ON]->(:ClinicalQuestion {id: 'q-ldl-target'}) WHERE s.id IN ['lodestar-2023', 'tst-2020', 'empathy-2018'] AND s.gateStatus = 'failed' RETURN count(s) AS n")
    #expect(bears.first?["n"] == "3")
    let rated = try store.rows(cypher: "MATCH (g:Study {id: 'esc-eas-2025-lipids'}) RETURN g.interestRating AS r")
    #expect(rated.first?["r"] == "4")
    let dissent = try store.rows(cypher: "MATCH (:Study {id: 'degam-053-024'})-[k:DISAGREES_WITH]->(:Study) RETURN count(k) AS n")
    #expect(dissent.first?["n"] == "2")
    let later = try store.rows(cypher: "MATCH (:Study)-[k:AFTER_CUTOFF_OF]->(:Study {id: 'degam-053-024'}) RETURN count(k) AS n")
    #expect(later.first?["n"] == "2")  // CTT and Lp(a)HORIZON pass the gate; WHS and Tel Aviv do not
    let retracted = try store.rows(cypher: "MATCH (s:Study {publicationStatus: 'retracted'}) RETURN s.pmid AS p")
    #expect(retracted.first?["p"] == "40192608")
    let about = try store.rows(cypher: "MATCH (:Study {id: 'esc-eas-2025-lipids'})-[k:ABOUT]->(:HealthRisk) RETURN count(k) AS n")
    #expect(about.first?["n"] == "1")
    let sourced = try store.rows(cypher: "MATCH (:ReferenceRange)-[k:SOURCED_FROM]->(:Study) RETURN count(k) AS n")
    #expect(sourced.first?["n"] == "173")
  }

  @Test func seedingTwiceChangesNothing() throws {
    let store = try HealthStore(path: Fixtures.tempStore())
    try store.initSchema()
    #expect(try !store.seedKnowledge().isEmpty)
    #expect(try store.seedKnowledge().isEmpty)
    #expect(try store.count("ReferenceRange") == 173)
  }
}

/// Port of tests/test_anamnesis.py: the same fixtures give the same findings and questions.
@Suite("Anamnesis", .serialized)
struct AnamnesisTests {
  static func store() throws -> HealthStore {
    let (store, _) = try Fixtures.loadedStore()
    try store.seedKnowledge()
    return store
  }

  @Test func findingsAndQuestionsMatchPython() throws {
    let plan = try Self.store().anamnesisPlan(today: "2026-11-15")
    let findings = (plan["findings"] as? [JSONObject] ?? []).compactMap { $0["id"] as? String }
    #expect(findings == ["lipids", "ntprobnp", "smoking_unknown"])
    let keys = (plan["questions"] as? [JSONObject] ?? []).compactMap { $0["key"] as? String }
    #expect(keys == ["lipid-medication", "diet-fat", "family-lipids", "family-cvd", "cardiac-symptoms",
                     "exercise-before-sample@2026-09-04", "smoking"])
    let known = (plan["known"] as? [JSONObject] ?? []).compactMap { $0["fact"] as? String }
    #expect(known == ["weight_series"])
    let ldl = (plan["findings"] as? [JSONObject])?.first?["values"] as? [JSONObject]
    #expect(ldl?.first?["trigger"] as? String == "high")
  }

  @Test func answeredQuestionsAreSkippedAndLinked() throws {
    let store = try Self.store()
    let counts = try store.storeAnamnesis([
      "smoking": "never",
      "exercise-before-sample@2026-09-04": ["codes": ["yes"], "basedOn": ["33762-6"], "findings": ["ntprobnp"]],
      "cardiac-symptoms": ["breathless", "palpitations"],
    ], authored: "2026-11-15T09:00:00Z")
    #expect(counts == ["answers": 3, "riskFactors": 1, "basedOn": 1])
    let plan = try store.anamnesisPlan(today: "2026-11-15")
    let findings = (plan["findings"] as? [JSONObject] ?? []).compactMap { $0["id"] as? String }
    #expect(!findings.contains("smoking_unknown"))
    let keys = (plan["questions"] as? [JSONObject] ?? []).compactMap { $0["key"] as? String }
    #expect(!keys.contains("exercise-before-sample@2026-09-04") && !keys.contains("cardiac-symptoms"))
    let context = try store.rows(cypher: "MATCH (a:Answer {linkId: 'exercise-before-sample'})-[:BASED_ON]->(c) RETURN a.context AS d, c.code AS c")
    #expect(context.first?["d"] == "2026-09-04" && context.first?["c"] == "33762-6")
  }

  @Test func theInboxCarriesAnswersToTheAppsGraph() throws {
    let store = try Self.store()
    let inbox = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
    let sent = try AnamnesisInbox.submit(["smoking": "never", "diet-fat": "rarely"], source: "claude", into: inbox)
    #expect(sent.answers == 2)
    #expect(throws: (any Error).self) {
      try AnamnesisInbox.submit(["smoking": "sometimes"], source: "claude", into: inbox)
    }
    let log = AnamnesisInbox.apply(from: inbox, to: store)
    #expect(log == ["Anamnesis: 2 answers stored"])
    #expect(try store.count("Answer") == 2)
    #expect(try FileManager.default.contentsOfDirectory(atPath: inbox.path).isEmpty)
  }

  @Test func aWrongAnswerNeverReachesTheGraph() throws {
    let store = try Self.store()
    #expect(throws: (any Error).self) { try store.storeAnamnesis(["smoking": "sometimes"]) }
    #expect(throws: (any Error).self) { try store.storeAnamnesis(["alcohol": ["none", "1-7"]]) }
    #expect(throws: (any Error).self) { try store.storeAnamnesis(["nonsense": "yes"]) }
    #expect(try store.count("Answer") == 0)
  }
}

/// Port of tests/test_protocols.py: the same seed, the same scores, answers stored with SNOMED CT codes.
@Suite("Anamnesis protocols", .serialized)
struct ProtocolsTests {
  static func store() throws -> HealthStore {
    let (store, _) = try Fixtures.loadedStore()
    try store.seedKnowledge()
    return store
  }

  @Test func theCategorySeedsLikePython() throws {
    let store = try Self.store()
    #expect(try store.seedProtocols() == ["protocols": 10, "items": 63, "snomedCodes": 58, "riskLinks": 22, "answerCodes": 63])
    #expect(try store.seedProtocols().isEmpty)  // current: nothing to do
    let never = try store.rows(cypher: "MATCH (:ProtocolItem {linkId: 'smoking'})-[r:ANSWER_CODE]->(s:SnomedCode) WHERE r.option = 'never' RETURN s.code AS c")
    #expect(never.first?["c"] == "266919005")
  }

  @Test func thePlantBasedDietGroupFollowsAHS2() throws {
    func g(_ a: [String: String]) -> JSONObject? {
      Protocols.plantSummary(Dictionary(uniqueKeysWithValues: a.map { ("plant-\($0.key)", [$0.value]) }))
    }
    #expect(g(["meat": "never", "fish": "never", "eggs": "never", "dairy": "<1/month"])?.string("snomed") == "1255165006")
    #expect(g(["meat": "never", "fish": "never", "eggs": "1-3/month", "dairy": "1+/week"])?.string("band") == "lacto-ovo-vegetarian")
    #expect(g(["meat": "<1/month", "fish": "1+/week"])?.string("band") == "pesco-vegetarian")
    #expect(g(["meat": "1-3/month", "fish": "1-3/month"])?.string("band") == "semi-vegetarian")
    #expect(g(["meat": "1+/week"])?.string("band") == "non-vegetarian")
    let noB12 = try #require(g(["meat": "never", "fish": "never", "eggs": "never", "dairy": "never", "b12": "no"]))
    #expect(noB12["flag"] as? Bool == true && noB12["complete"] as? Bool == true)
    #expect(g(["meat": "never"])?["complete"] as? Bool == false)
    let store = try Self.store()
    let r = try store.storeProtocol("plant-based", ["plant-meat": "never", "plant-fish": "never", "plant-eggs": "never",
                                                    "plant-dairy": "never", "plant-b12": "no"])
    #expect(r.string("band") == "vegan")
    let risks = try store.rows(cypher: "MATCH (:QuestionnaireResponse {protocol: 'plant-based'})-[:RISK_FACTOR_FOR]->(h) RETURN h.id AS h")
    #expect(risks.map { $0["h"] } == ["fitness"])
  }

  @Test func scoresFollowThePublishedPoints() throws {
    let findrisc = try #require(Protocols.definition("findrisc"))
    let full = ["findrisc-age": ["55-64"], "findrisc-bmi": [">30"], "findrisc-waist": ["large"],
                "findrisc-activity": ["no"], "findrisc-vegetables": ["not-daily"], "findrisc-bp-drugs": ["yes"],
                "findrisc-glucose": ["yes"], "findrisc-family": ["close"]]
    let s = try #require(Protocols.score(findrisc, full))
    #expect(s["value"] as? Double == 25 && s["band"] as? String == "very high" && s["flag"] as? Bool == true)
    let part = try #require(Protocols.score(findrisc, ["findrisc-glucose": ["yes"]]))
    #expect(part["value"] as? Double == 5 && part["min"] as? Double == 5 && part["max"] as? Double == 26)
    let audit = try #require(Protocols.definition("audit-c"))
    let three = ["audit-c-1": ["2-3-week"], "audit-c-2": ["1-2"], "audit-c-3": ["never"]]
    #expect(Protocols.score(audit, three, sex: "female")?["flag"] as? Bool == true)
    #expect(Protocols.score(audit, three, sex: "male")?["flag"] as? Bool == false)
    #expect(Protocols.score(audit, ["audit-c-1": ["never"]])?["value"] as? Double == 0)
    let le8 = try #require(Protocols.definition("le8"))
    let l = try #require(Protocols.score(le8, [
      "le8-activity": ["150+"], "le8-nicotine": ["current"], "le8-home-smoke": ["yes"], "le8-sleep": ["7-9"],
      "le8-bmi": ["<25"], "le8-lipids": ["<130"], "le8-lipid-drug": ["yes"], "le8-glucose": ["normal"],
      "le8-bp": ["<120"], "le8-bp-drug": ["no"]]))
    #expect(l["value"] as? Double == 83 && l["band"] as? String == "high")
    #expect((l["metrics"] as? [String: Double])?["lipids"] == 80 && (l["metrics"] as? [String: Double])?["nicotine"] == 0)
  }

  @Test func theInboxStoresAProtocolWithItsSnomedCodes() throws {
    let store = try Self.store()
    let inbox = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
    try AnamnesisInbox.submitProtocol("tobacco", ["smoking": "current", "tobacco-amount": "occasional"],
                                      source: "graph3d", into: inbox)
    try AnamnesisInbox.submitProtocol("family-cvd", [
      "family-cvd-who": ["father", "mother"], "family-cvd-father-age": "65+", "family-cvd-mother-age": "65+"],
      source: "graph3d", into: inbox)
    #expect(throws: (any Error).self) {
      try AnamnesisInbox.submitProtocol("tobacco", ["smoking": "sometimes"], source: "graph3d", into: inbox)
    }
    #expect(AnamnesisInbox.waiting(try FileManager.default.contentsOfDirectory(atPath: inbox.path)))
    let log = AnamnesisInbox.apply(from: inbox, to: store)
    #expect(log == ["Tobacco use: 2 answers stored", "Family history of heart disease: 3 answers stored, later in life"])
    let coded = try store.rows(cypher: "MATCH (a:Answer)-[:CODED_BY]->(s:SnomedCode) WHERE a.linkId IN ['smoking', 'tobacco-amount'] RETURN a.linkId AS l, s.code AS c ORDER BY l")
    #expect(coded.map { $0["c"] ?? "" } == ["77176002", "230059006"])
    // The data-driven anamnesis now knows the smoking status and the family history.
    let plan = try store.anamnesisPlan(today: "2026-11-15")
    let findings = (plan["findings"] as? [JSONObject] ?? []).compactMap { $0["id"] as? String }
    let keys = (plan["questions"] as? [JSONObject] ?? []).compactMap { $0["key"] as? String }
    #expect(!findings.contains("smoking_unknown") && !keys.contains("family-cvd"))
    #expect(throws: (any Error).self) { try store.storeProtocol("lipid-therapy", ["lipid-from": ["text": "spring"]]) }
  }

  @Test func anAssessmentIsStoredWithItsValuesRisksAndAnswers() throws {
    let store = try Self.store()
    try store.storeProtocol("tobacco", ["smoking": "current", "tobacco-amount": "occasional"],
                            authored: "2026-11-15T10:00:00Z")
    let ferritin = try store.rows(cypher: "MATCH (o:Observation)-[:CODED_BY]->(:LoincCode {code: '2276-4'}) RETURN o.resourceId AS id ORDER BY id")
      .compactMap { $0["id"] }
    #expect(throws: (any Error).self) {
      try Assessments.validate(["title": "x", "findings": [["kind": "diagnosis", "title": "y"]]])
    }
    #expect(throws: (any Error).self) { try Assessments.validate(["title": "x", "findings": [Any]()]) }
    let inbox = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
    try AnamnesisInbox.submitAssessment([
      "title": "Anamnesis 2026-11-15", "summary": "Main risk cardiovascular.", "protocols": ["tobacco", "le8"],
      "findings": [
        ["kind": "risk", "severity": "watch", "title": "Smoking, even occasionally", "risks": ["cardiovascular"]],
        ["kind": "data-quality", "title": "Check a value", "observations": Array(ferritin.prefix(2)) + ["no-such-value"]],
      ],
    ], source: "claude", into: inbox)
    #expect(AnamnesisInbox.waiting(try FileManager.default.contentsOfDirectory(atPath: inbox.path)))
    #expect(AnamnesisInbox.apply(from: inbox, to: store) == ["Assessment: 2 findings stored, 2 linked to values"])
    let links = try store.rows(cypher: """
      MATCH (a:Assessment)-[:HAS_FINDING]->(f:Finding) OPTIONAL MATCH (f)-[:ABOUT]->(o) OPTIONAL MATCH (f)-[:CONCERNS]->(h)
      RETURN f.order AS n, count(DISTINCT o) AS values, count(DISTINCT h) AS risks ORDER BY n
      """)
    #expect(links.map { [$0["values"] ?? "", $0["risks"] ?? ""] } == [["0", "1"], ["2", "0"]])
    let based = try store.rows(cypher: "MATCH (:Assessment)-[:BASED_ON]->(r:QuestionnaireResponse) RETURN r.protocol AS p")
    #expect(based.map { $0["p"] ?? "" } == ["tobacco"])
    #expect(throws: (any Error).self) {
      try store.storeAssessment(["title": "x", "findings": [["kind": "risk", "title": "y", "risks": ["cancer"]]]])
    }
  }

  @Test func theThreeDViewHasEveryNodeAndTheProtocols() throws {
    let store = try Self.store()
    try store.seedProtocols()
    try store.storeProtocol("tobacco", ["smoking": "current", "tobacco-amount": "occasional"], authored: "2026-11-15T10:00:00Z")
    let data = try store.graph3DData(today: "2026-11-15")
    let nodes = data["nodes"] as? [JSONObject] ?? [], links = data["links"] as? [JSONObject] ?? []
    #expect(nodes.count == Int(try store.rows(cypher: "MATCH (n) RETURN count(n) AS n").first?["n"] ?? "") ?? -1)
    #expect(links.count == Int(try store.rows(cypher: "MATCH ()-[r]->() RETURN count(r) AS n").first?["n"] ?? "") ?? -1)
    let groups = Set(nodes.compactMap { $0["g"] as? String })
    #expect(groups.isSuperset(of: ["Lab value", "LoincCode", "HealthRisk", "Anamnesis protocol", "Protocol question", "Your answer"]))
    let plan = data["protocols"] as? JSONObject ?? [:]
    let protocols = plan["protocols"] as? [JSONObject] ?? []
    #expect(protocols.count == Protocols.ids.count)
    // Answered today: last in the list, its answers prefilled; LE8 takes the smoking answer.
    #expect(protocols.last?["id"] as? String == "tobacco")
    let le8 = try #require(protocols.first { $0["id"] as? String == "le8" })
    let nicotine = (le8["items"] as? [JSONObject] ?? []).first { $0["linkId"] as? String == "le8-nicotine" }
    #expect((nicotine?["prefilled"] as? JSONObject)?["code"] as? String == "current")
    let page = try store.graph3DPage(template: "<script>const DATA = /*DATA*/null;</script>", today: "2026-11-15")
    #expect(page.hasPrefix("<script>const DATA = {") && !page.contains("/*DATA*/"))
    #expect(data["lang"] as? String == "en")
    // German: the page is told its language, and the protocols come in German.
    let german = try store.graph3DData(today: "2026-11-15", language: .de)
    #expect(german["lang"] as? String == "de")
    let germanPlan = german["protocols"] as? JSONObject ?? [:]
    #expect((germanPlan["protocols"] as? [JSONObject] ?? []).count == Protocols.ids.count)
    let germanPage = try store.graph3DPage(template: "<script>const DATA = /*DATA*/null;</script>", today: "2026-11-15", language: .de)
    #expect(germanPage.contains("\"lang\":\"de\""))
  }

  /// With GRAPH3D_PARITY_DB set: writes the page data of that store to GRAPH3D_PARITY_OUT, for
  /// tests/graph3d_parity.py to compare with scripts/graph3d.py.
  @Test func writeThreeDDataForParity() throws {
    let env = ProcessInfo.processInfo.environment
    guard let db = env["GRAPH3D_PARITY_DB"], let out = env["GRAPH3D_PARITY_OUT"] else { return }
    let store = try HealthStore(path: db, readOnly: true)
    let data = try store.graph3DData(today: "2026-11-15")
    try JSONSerialization.data(withJSONObject: data, options: [.sortedKeys]).write(to: URL(fileURLWithPath: out))
  }
}

