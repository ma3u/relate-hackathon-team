import Foundation
import Relate
import Testing

@testable import HealthGraph

/// What measured values answer in the protocols: the cases of fixtures/prefill_cases.json, which
/// tests/test_protocols.py runs too, and how the form shows and stores them. All values are made up.
@Suite("Protocol prefill", .serialized)
struct ProtocolPrefillTests {
  nonisolated(unsafe) static let file =
    (try? JSON.object(Data(contentsOf: Fixtures.root.appendingPathComponent("fixtures/prefill_cases.json")))) ?? [:]

  static func store(_ observations: [JSONObject], sex: String? = nil, today: String) throws -> HealthStore {
    let store = try HealthStore(path: try Fixtures.tempStore())
    try store.initSchema()
    try store.ensurePatient(birthYear: 1970, sex: sex)
    let iso = ISO8601DateFormatter()
    let end = try #require(iso.date(from: today + "T00:00:00Z"))
    var n = 0
    func add(_ o: JSONObject, date: String, kind: String?) throws {
      n += 1
      _ = try store.connection.query("""
        MATCH (p:Patient) MERGE (c:LoincCode {code: $code})
        CREATE (p)-[:HAS_OBSERVATION]->(:Observation {resourceId: $id, effectiveDate: $date, unit: $unit,
          valueQuantity: $value, comparator: $comparator, sourceKind: $kind})-[:CODED_BY]->(c)
        """, [
          "id": .string("o\(n)"), "code": JSON.cypher(o["code"]), "date": .string(date), "unit": JSON.cypher(o["unit"]),
          "value": .float(Anamnesis.double(o["value"]) ?? 0), "comparator": JSON.cypher(o["comparator"]),
          "kind": kind.map(CypherValue.string) ?? .null,
        ])
    }
    for o in observations {
      if let weeks = o["weeks"] as? Int {
        for w in 1...weeks {
          try add(o, date: String(iso.string(from: end - Double(w) * 7 * 86_400).prefix(10)), kind: "device-weekly-mean")
        }
      } else {
        try add(o, date: o.string("date") ?? today, kind: nil)
      }
    }
    return store
  }

  static func prefilled(_ plan: JSONObject) -> [String: JSONObject] {
    var out: [String: JSONObject] = [:]
    for p in plan.objects("protocols") {
      for i in p.objects("items") { out[i.string("linkId") ?? ""] = i.object("prefilled") ?? [:] }
    }
    return out
  }

  @Test func theCasesOfThePythonReference() throws {
    let today = try #require(Self.file.string("today")), cases = Self.file.objects("cases")
    #expect(cases.count > 30)
    for c in cases {
      let name = c.string("name") ?? "", sex = c.string("sex")
      let store = try Self.store(c.objects("observations"), sex: sex, today: today)
      for a in c.objects("answers") {
        _ = try store.connection.query("""
          MATCH (p:Patient) CREATE (p)-[:HAS_RESPONSE]->(:QuestionnaireResponse {authored: $authored})
            -[:HAS_ANSWER]->(:Answer {linkId: $link, codes: [$code], authored: $authored, prefilled: $prefilled})
          """, [
            "authored": JSON.cypher(a["authored"]), "link": JSON.cypher(a["link"]), "code": JSON.cypher(a["code"]),
            "prefilled": JSON.cypher(a["prefilled"]),
          ])
      }
      let pre = Self.prefilled(try store.protocolPlan(today: today, birthYear: nil, sex: sex))
      for (link, want) in c.object("expect") ?? [:] {
        #expect(pre[link]?.string("code") == want as? String, "\(name): \(link)")
      }
      for (link, want) in c.object("texts") ?? [:] {
        #expect(pre[link]?.string("text") == want as? String, "\(name): \(link)")
      }
    }
  }

  nonisolated(unsafe) static let measured: [JSONObject] = [
    ["code": "8480-6", "value": 128, "unit": "mm[Hg]", "date": "2026-10-01"],
    ["code": "8462-4", "value": 78, "unit": "mm[Hg]", "date": "2026-10-01"],
    ["code": "2093-3", "value": 212, "unit": "mg/dL", "date": "2026-10-01"],
    ["code": "2085-9", "value": 48.5, "unit": "mg/dL", "date": "2026-10-01"],
  ]

  @Test func germanTextsAreGerman() throws {
    let store = try Self.store(Self.measured + [["code": "93832-4", "value": 6.5, "unit": "h/d", "weeks": 5]], today: "2026-11-15")
    let pre = Self.prefilled(try store.protocolPlan(today: "2026-11-15", birthYear: nil, sex: nil, language: .de))
    #expect(pre["le8-bp"]?.string("text") == "Blutdruck 128/78 mmHg am \(German.date("2026-10-01"))")
    #expect(pre["le8-lipids"]?.string("text") == "Gesamtcholesterin 212 minus HDL 48,5 mg/dL am \(German.date("2026-10-01"))")
    #expect(pre["le8-sleep"]?.string("text") == "Apple Watch, Mittel 6,5 Std./Nacht über 5 Wochen bis \(German.date("2026-11-08"))")
  }

  /// The form ticks the measured answer, stores it with the value it rests on, and takes a newer value
  /// over only while the person has not changed the answer.
  @Test func theFormTicksStoresAndUpdates() throws {
    let today = "2026-11-15"
    var form = AnamnesisForm()
    let store = try Self.store(Self.measured, today: today)
    form.apply(try AnamnesisForm.plans(of: store, today: today, language: .en))
    #expect(form.choice("le8-bp", "le8") == ["120-129"] && form.choice("le8-lipids", "le8") == ["160-189"])
    let bp = try #require(form.protocolAnswers("le8")["le8-bp"] as? JSONObject)
    #expect(bp.string("prefilled") == "128/78 mmHg on 2026-10-01" && bp.string("observation") == "o1")

    let entry = try HealthEntry(questionnaire: "le8", answers: form.protocolAnswers("le8"), source: "iphone-app")
    #expect(try store.merge([entry]) == (1, 0))
    let links = try store.rows(cypher:
      "MATCH (a:Answer {linkId: 'le8-bp'})-[:PREFILLED_FROM]->(o:Observation) RETURN o.resourceId AS o")
    #expect(links == [["o": "o1"]])

    form.setChoice("le8-lipids", "le8", ["<130"])  // changed by hand
    let newer = try Self.store([
      ["code": "8480-6", "value": 142, "unit": "mm[Hg]", "date": "2026-11-10"],
      ["code": "8462-4", "value": 85, "unit": "mm[Hg]", "date": "2026-11-10"],
      ["code": "43396-1", "value": 230, "unit": "mg/dL", "date": "2026-11-10"],
    ], today: today)
    form.apply(try AnamnesisForm.plans(of: newer, today: today, language: .en))
    #expect(form.choice("le8-bp", "le8") == ["140-159"])
    #expect(form.choice("le8-lipids", "le8") == ["<130"])
    let kept = try #require(form.protocolAnswers("le8")["le8-lipids"] as? JSONObject)
    #expect(kept["prefilled"] == nil && kept["observation"] == nil)
  }

  /// A prefilled answer the person changed is still theirs when the form opens again, also after it was
  /// saved a second time, in both languages, until a newer value comes.
  @Test(arguments: [DoctorLetter.Language.en, .de]) func aCorrectedAnswerIsShownAgain(_ language: DoctorLetter.Language) throws {
    let today = String(ISO8601DateFormatter().string(from: Date()).prefix(10))
    let store = try Self.store(Self.measured, today: today)
    func open() throws -> AnamnesisForm {
      var form = AnamnesisForm()
      form.apply(try AnamnesisForm.plans(of: store, today: today, language: language))
      return form
    }
    func save(_ form: AnamnesisForm, _ authored: String) throws {
      let entry = try HealthEntry(questionnaire: "le8", answers: form.protocolAnswers("le8"), source: "iphone-app", authored: authored)
      #expect(try store.merge([entry]) == (1, 0))
    }
    var form = try open()
    #expect(form.choice("le8-lipids", "le8") == ["160-189"])
    form.setChoice("le8-lipids", "le8", ["<130"])
    try save(form, "2026-11-01T08:00:00Z")
    #expect(try open().choice("le8-lipids", "le8") == ["<130"])
    #expect(try open().choice("le8-bp", "le8") == ["120-129"])
    try save(try open(), "2026-11-02T08:00:00Z")
    #expect(try open().choice("le8-lipids", "le8") == ["<130"])

    _ = try store.connection.query("""
      MATCH (p:Patient) MERGE (c:LoincCode {code: '43396-1'})
      CREATE (p)-[:HAS_OBSERVATION]->(:Observation {resourceId: 'new', effectiveDate: '2026-11-10', unit: 'mg/dL', valueQuantity: 230.0})-[:CODED_BY]->(c)
      """, [:])
    #expect(try open().choice("le8-lipids", "le8") == ["220+"])
  }
}
