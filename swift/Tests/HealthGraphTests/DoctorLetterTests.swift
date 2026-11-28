import Foundation
import Relate
import Testing

@testable import HealthGraph

/// The doctor's letter on the synthetic fixtures: its sections, a value seen twice counted once,
/// ranges only in the value's unit and valid on its date, the specialist's focus, both languages.
@Suite("Doctor's letter", .serialized)
struct DoctorLetterTests {
  static let today = "2026-11-15"

  /// The three synthetic reports, the knowledge layer, 60 synthetic Apple Watch weeks and two answers.
  static func store() throws -> HealthStore {
    let (store, _) = try Fixtures.loadedStore()
    try store.seedKnowledge()
    let patient = try store.singlePatient()
    var rows: [Row] = []
    for week in 0..<60 {
      let end = DoctorLetter.addDays("2026-11-08", -7 * week)
      let start = DoctorLetter.addDays(end, -6)
      let recent = week < 12
      for (code, unit, value, display) in [
        ("40443-4", "/min", recent ? 56.0 : 60.0, "Resting heart rate"),
        ("55411-3", "min/d", recent ? 40.0 : 25.0, "Exercise minutes"),
        ("94122-9", "mL/min/kg", recent ? 41.0 : 39.0, "VO2 max"),
      ] {
        rows.append([
          "resourceId": .string("\(patient)-wear-\(code)-\(start)"), "code": .string(code),
          "display": .string(display), "valueQuantity": .float(value), "unit": .string(unit),
          "effectiveStart": .string(start), "effectiveDate": .string(end), "category": "activity",
          "status": "final", "sourceKind": .string(FHIR.wearableSourceKind), "hubEligible": true,
        ])
      }
    }
    try store.importWearables(patientId: patient, rows: rows)
    try store.storeAnamnesis(
      ["smoking": ["codes": ["never"], "text": "never smoked"], "exercise": "2.5-5h"],
      source: "mac-app", authored: "2026-11-10T09:00:00Z")
    return store
  }

  @Test func theGPLetterHasEverySection() throws {
    let letter = try Self.store().doctorLetter(.gp, today: Self.today)
    #expect(letter.reportCount == 3 && letter.valueCount == 21)
    #expect(letter.latest.map(\.date) == ["2026-09-04"])
    #expect(letter.latest.first?.performer == "Praxis Dr. Muster")
    let ldl = try #require(letter.trends.first { $0.code == "2089-1" })
    #expect(ldl.values.map(\.date) == ["2026-03-12", "2026-06-10", "2026-09-04"])
    #expect(ldl.direction == .falling && ldl.last.flag == .high)
    #expect(ldl.last.guideline?.source.hasPrefix("ESC/EAS 2019") == true)
    #expect(ldl.last.sourceLine == "LDL-Cholesterin  141  mg/dl  < 116")
    // Apple Watch: the 12 weeks to the newest week against the 52 before.
    let rest = try #require(letter.vitals.first { $0.code == "40443-4" })
    #expect(rest.recentWeeks == 12 && rest.recentMean == 56 && rest.priorWeeks == 48 && rest.priorMean == 60)
    #expect(letter.window?.to == "2026-11-08")
    #expect(letter.activity.map(\.code) == ["55411-3", "94122-9"])
    #expect(letter.exerciseAnswer?.labels == ["2.5 to 5 hours"])
    #expect(letter.answers.first { $0.linkId == "smoking" }?.text == "never smoked")
    // Out-of-range values and the plan's tests become questions.
    #expect(letter.questions.contains { if case .outOfRange(let v, _) = $0 { return v.code == "2089-1" } else { return false } })
    #expect(letter.questions.contains { if case .test = $0 { return true } else { return false } })
  }

  @Test func aValueSeenInTwoReportsCountsOnce() throws {
    let store = try Self.store()
    try store.importReport(FHIR.parseBundle(DuplicateTests.asDigital(Fixtures.bundle(Fixtures.golden)), reportId: "rescan"))
    let letter = try store.doctorLetter(.gp, today: Self.today)
    #expect(letter.valueCount == 21)
    let hba1c = try #require(letter.trends.first { $0.code == "4548-4" })
    #expect(hba1c.values.map(\.date) == ["2026-03-12", "2026-06-10", "2026-09-04"])
    #expect(letter.latest.flatMap(\.values).filter { $0.code == "4548-4" }.count == 1)
  }

  @Test func aRangeAppliesOnlyInItsUnitAndOnItsDates() {
    typealias R = DoctorLetter.Range
    let old = R(low: nil, high: 130, unit: "mg/dL", sex: "any", validFrom: "2010-01-01", validUntil: "2019-01-01",
                source: "old", supersededBy: "new")
    let new = R(low: nil, high: 116, unit: "mg/dL", sex: "any", validFrom: "2019-01-01", validUntil: nil,
                source: "new", supersededBy: nil)
    let female = R(low: nil, high: 100, unit: "mg/dL", sex: "female", validFrom: "2019-01-01", validUntil: nil,
                   source: "female", supersededBy: nil)
    let ranges = [old, new, female]
    #expect(DoctorLetter.range(ranges, unit: "mg/dl", date: "2026-09-04", sex: "male")?.source == "new")
    #expect(DoctorLetter.range(ranges, unit: "mg/dL", date: "2026-09-04", sex: "female")?.source == "female")
    #expect(DoctorLetter.range(ranges, unit: "mg/dL", date: "2015-05-01", sex: nil)?.source == "old")
    #expect(DoctorLetter.range(ranges, unit: "mmol/L", date: "2026-09-04", sex: nil) == nil)
    #expect(DoctorLetter.range(ranges, unit: "mg/dL", date: "2009-12-31", sex: nil) == nil)
    #expect(DoctorLetter.range(ranges, unit: nil, date: "2026-09-04", sex: nil) == nil)
  }

  @Test func theSpecialistLetterKeepsToTheRisk() throws {
    let store = try Self.store()
    let letter = try store.doctorLetter(.specialist("diabetes"), today: Self.today)
    #expect(letter.riskName == "Type 2 diabetes")
    #expect(!letter.trends.isEmpty && letter.trends.allSatisfy { $0.code.map(letter.markers.contains) == true })
    #expect(Set(letter.trends.compactMap(\.code)) == ["4548-4", "29463-7"])
    #expect(letter.latest.flatMap(\.values).allSatisfy { $0.code.map(letter.markers.contains) == true })
    #expect(letter.vitals.isEmpty && letter.activity.isEmpty)  // no diabetes marker among the watch's
    #expect(letter.links.contains { $0.fromId == "diabetes" && $0.toId == "cardiovascular" })
    #expect(letter.answers.allSatisfy { DoctorLetter.risks(linkId: $0.linkId, protocolId: $0.protocolId).contains("diabetes") })
    #expect(letter.answers.contains { $0.linkId == "exercise" })
    let fitness = try store.doctorLetter(.specialist("fitness"), today: Self.today)
    #expect(fitness.vitals.map(\.code) == ["40443-4"] && fitness.activity.map(\.code) == ["94122-9"])
    #expect(throws: (any Error).self) { try store.doctorLetter(.specialist("cancer"), today: Self.today) }
    let risks = try store.letterRisks()
    #expect(risks.map(\.id).contains("cardiovascular") && (risks.first { $0.id == "bone" }?.values ?? -1) == 0)
  }

  /// Sex and gender the person sent from the iPhone (Patient.gender) head the letter in both languages.
  @Test func sharedSexAndGenderHeadTheLetter() throws {
    let store = try Self.store()
    let before = try store.doctorLetter(.gp, today: Self.today)
    #expect(before.markdown(language: .en).contains("- **Sex / gender:** not shared"))
    try store.importReport(FHIR.parseBundle(Self.withPatientGender(Fixtures.bundle(Fixtures.golden), "male"), reportId: "sex"))
    let letter = try store.doctorLetter(.gp, today: Self.today)
    #expect(letter.sex == "male")
    #expect(letter.markdown(language: .en).contains("- **Sex / gender:** male"))
    #expect(letter.markdown(language: .de).contains("- **Geschlecht:** männlich"))
    #expect(letter.html(language: .de).contains("<td>Geschlecht</td><td>männlich</td>"))
  }

  static func withPatientGender(_ bundle: JSONObject, _ gender: String) -> JSONObject {
    var bundle = bundle
    var entries = bundle["entry"] as? [JSONObject] ?? []
    for i in entries.indices {
      guard var r = entries[i]["resource"] as? JSONObject, r["resourceType"] as? String == "Patient" else { continue }
      r["gender"] = gender
      entries[i]["resource"] = r
    }
    bundle["entry"] = entries
    return bundle
  }

  /// The short letter: red for a risk marker outside a guideline target, a chart for it, at most seven topics.
  @Test func theShortLetterRanksRedThenYellow() throws {
    let letter = try Self.store().doctorLetter(.gp, today: Self.today)
    // Both risk markers above their guideline targets three times; NT-proBNP the furthest above.
    #expect(letter.priorities.prefix(2).map { $0.latest.code } == ["33762-6", "2089-1"])
    let ldl = letter.priorities[1]
    #expect(ldl.level == .red && ldl.outside == 3)
    #expect(ldl.series.map(\.date) == ["2026-03-12", "2026-06-10", "2026-09-04"])
    #expect(letter.priorities.last?.level == .yellow && letter.priorities.last?.latest.code == "2276-4")
    #expect(letter.priorities.filter { $0.level == .red }.count <= DoctorLetter.redLimit)
    #expect(letter.priorities.filter { $0.level == .yellow }.count <= DoctorLetter.yellowLimit)
    // Red before yellow.
    let levels = letter.priorities.map(\.level)
    #expect(levels == levels.sorted { $0 == .red && $1 == .yellow })
    let de = letter.html(language: .de, detail: .brief)
    #expect(de.contains("Kurzfassung") && de.contains("Rot: zu besprechen") && de.contains("<svg class=\"chart\""))
    #expect(de.contains("Ziel ≤ 116") && de.contains("optimal ≤ 55"))
    #expect(!de.contains("<script") && !de.contains("src=") && !de.contains("<link"))  // nothing loaded, nothing run
    let en = letter.markdown(language: .en, detail: .brief)
    #expect(en.contains("| 🔴 Red |") && en.contains("My questions") && !en.contains("Apple Watch vital"))
    #expect(letter.markdown(language: .en, detail: .full).contains("Apple Watch vital trends"))
  }

  /// "<5" against an upper limit of 0.5 may be anything below 5: not flagged. "<5" under 10 is low.
  @Test func aPrintedBoundIsJudgedOnlyWhereItSettles() {
    #expect(DoctorLetter.flag(5, comparator: "<", low: nil, high: 0.5) == nil)
    #expect(DoctorLetter.flag(5, comparator: "<", low: 10, high: nil) == .low)
    #expect(DoctorLetter.flag(5, comparator: "<", low: nil, high: 6) == .ok)
    #expect(DoctorLetter.flag(90, comparator: ">", low: nil, high: 60) == .high)
    #expect(DoctorLetter.flag(90, comparator: ">", low: 100, high: nil) == nil)
    #expect(DoctorLetter.flag(5, comparator: nil, low: nil, high: 0.5) == .high)
  }

  /// One analyte across units, where the factor is fixed; never guessed.
  @Test func unitsConvertOnlyByFixedFactors() throws {
    let ldl = try #require(DoctorLetter.convert(200, from: "mg/dL", to: "mmol/L", analyte: "cholesterol-ldl"))
    #expect(abs(ldl - 5.172) < 0.001)
    #expect(DoctorLetter.convert(1.2, from: "g/L", to: "mg/dL", analyte: "apolipoprotein-b") == 120)
    #expect(DoctorLetter.convert(30, from: "mg/dL", to: "nmol/L", analyte: "lipoprotein-a") == nil)
    #expect(DoctorLetter.convert(5, from: "mg/dL", to: "mmol/L", analyte: "creatinine") == nil)
    #expect(DoctorLetter.convert(20, from: "ng/mL", to: "nmol/L", analyte: "vitamin-d").map { ($0 * 10).rounded() / 10 } == 49.9)
  }

  /// A questionnaire's source is named and linked, the address printed for the paper copy.
  @Test func questionnaireSourcesAreLinked() throws {
    let w = DoctorLetter.Words(language: .de)
    let le8 = try #require(w.protocolSource("le8"))
    #expect(le8.text.contains("Lloyd-Jones") && le8.url == "https://doi.org/10.1161/CIR.0000000000001078")
    #expect(w.protocolSources(["le8", "findrisc", "le8"]).count == 2)
    let store = try Self.store()
    try store.storeProtocol("le8", ["le8-nicotine": "quit-5y"], authored: "2026-11-10T09:00:00Z")
    let letter = try store.doctorLetter(.gp, today: Self.today)
    let html = letter.html(language: .en)
    #expect(html.contains("Sources of the questionnaires")
      && html.contains("<a href=\"https://doi.org/10.1161/CIR.0000000000001078\">"))
  }

  @Test func germanAndEnglish() throws {
    let letter = try Self.store().doctorLetter(.gp, today: Self.today)
    let de = letter.html(language: .de), en = letter.html(language: .en)
    #expect(de.contains("<html lang=\"de\">") && de.contains("Arztbrief für die Hausarztpraxis"))
    #expect(de.contains("Aktuelle Laborwerte") && de.contains("Vitalwerte der Apple Watch") && de.contains("Sport und Aktivität"))
    #expect(de.contains("Anamnese") && de.contains("Fragen an die Ärztin oder den Arzt") && de.contains("Keine Diagnose"))
    #expect(de.contains("04.09.2026: 5,4 %"))
    #expect(en.contains("Doctor's letter for my GP") && en.contains("2026-09-04: 5.4 %") && en.contains("Not a diagnosis"))
    #expect(!de.contains("src=") && !de.contains("<script") && !de.contains("<link"))  // nothing loaded, nothing run
    let md = letter.markdown(language: .en)
    #expect(md.hasPrefix("# Doctor's letter for my GP") && md.contains("## 2. Latest lab tests"))
    #expect(md.contains("| LDL-Cholesterin | **141 mg/dL ↑** |"))
    let specialist = try Self.store().doctorLetter(.specialist("cardiovascular"), today: Self.today)
    #expect(specialist.html(language: .de).contains("Facharztpraxis: Herz-Kreislauf-Erkrankung"))
    #expect(specialist.markdown(language: .en).contains("Related risks"))
    #expect(DoctorLetter.Language(locale: Locale(identifier: "de_AT")) == .de)
    #expect(DoctorLetter.Language(locale: Locale(identifier: "fr_FR")) == .en)
  }

  /// With DOCTOR_LETTER_DB and DOCTOR_LETTER_OUT set: renders that store's letters (GP and
  /// cardiovascular, German and English) into the folder, to look at.
  @Test func renderLettersForReview() throws {
    let env = ProcessInfo.processInfo.environment
    guard let db = env["DOCTOR_LETTER_DB"], let out = env["DOCTOR_LETTER_OUT"] else { return }
    let store = try HealthStore(path: db, readOnly: true)
    for (name, variant) in [("gp", DoctorLetter.Variant.gp), ("cardiovascular", .specialist("cardiovascular"))] {
      let letter = try store.doctorLetter(variant, today: env["DOCTOR_LETTER_TODAY"])
      for lang in DoctorLetter.Language.allCases {
        for detail in DoctorLetter.Detail.allCases {
          let file = "\(out)/letter-\(name)-\(detail.rawValue)-\(lang.rawValue)"
          try letter.html(language: lang, detail: detail).write(toFile: file + ".html", atomically: true, encoding: .utf8)
          try letter.markdown(language: lang, detail: detail).write(toFile: file + ".md", atomically: true, encoding: .utf8)
        }
      }
    }
  }
}
