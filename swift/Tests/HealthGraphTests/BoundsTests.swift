import Foundation
import Relate
import Testing

@testable import HealthGraph

/// A result printed as a limit, "<5" or ">90", is judged only where the limit settles the question; otherwise it
/// "cannot be judged", never "within range": the cases of tests/test_bounds.py. All values are made up.
@Suite("Printed limits", .serialized)
struct BoundsTests {
  struct Case: Sendable {
    let value: Double, comparator: String?, low: Double?, high: Double?, side: String
  }

  static let cases: [Case] = [
    Case(value: 5, comparator: "<", low: 3, high: 30, side: "open"),  // may be under 3
    Case(value: 5, comparator: "<", low: 5, high: 30, side: "low"),
    Case(value: 5, comparator: "<", low: 10, high: 30, side: "low"),
    Case(value: 5, comparator: "<=", low: 5, high: 30, side: "open"),  // may be exactly 5
    Case(value: 5, comparator: "≤", low: 5, high: 30, side: "open"),
    Case(value: 5, comparator: "<=", low: 6, high: nil, side: "low"),
    Case(value: 5, comparator: "<", low: nil, high: 0.5, side: "open"),  // may be anything below 5
    Case(value: 5, comparator: "<", low: nil, high: 5, side: "ok"),
    Case(value: 5, comparator: "<=", low: nil, high: 5, side: "ok"),
    Case(value: 5, comparator: "<", low: 0, high: 6, side: "ok"),  // a lower limit of 0 rules nothing out
    Case(value: 5, comparator: "<", low: 0, high: 3, side: "open"),
    Case(value: 5, comparator: "<", low: 3, high: nil, side: "open"),
    Case(value: 90, comparator: ">", low: 60, high: 120, side: "open"),  // may be over 120
    Case(value: 90, comparator: ">", low: nil, high: 90, side: "high"),
    Case(value: 90, comparator: ">", low: nil, high: 60, side: "high"),
    Case(value: 90, comparator: ">=", low: nil, high: 90, side: "open"),  // may be exactly 90
    Case(value: 90, comparator: "≥", low: nil, high: 90, side: "open"),
    Case(value: 90, comparator: ">=", low: nil, high: 80, side: "high"),
    Case(value: 90, comparator: ">", low: 100, high: nil, side: "open"),
    Case(value: 90, comparator: ">", low: 90, high: nil, side: "ok"),
    Case(value: 90, comparator: ">", low: 60, high: nil, side: "ok"),
    Case(value: 90, comparator: nil, low: 60, high: 120, side: "ok"),
    Case(value: 90, comparator: "", low: 60, high: 80, side: "high"),
    Case(value: 5, comparator: nil, low: 5, high: 30, side: "ok"),
    Case(value: 3, comparator: nil, low: 5, high: 30, side: "low"),
  ]

  @Test(arguments: cases) func aLimitIsJudgedOnlyWhereItSettlesTheQuestion(_ c: Case) {
    #expect((DoctorLetter.flag(c.value, comparator: c.comparator, low: c.low, high: c.high)?.rawValue ?? "open") == c.side)
    let flag = Anamnesis.flag(c.value, c.low, c.high, comparator: c.comparator)
    #expect(flag == c.side || (c.side == "ok" && !DoctorLetter.isLimit(c.comparator) && flag.hasPrefix("at_limit")))
  }

  static func add(_ store: HealthStore, _ id: String, _ code: String, _ value: Double, _ unit: String,
                  _ comparator: String?, date: String) throws {
    let limit: CypherValue = comparator.map { .string($0) } ?? .null
    let parameters: [String: CypherValue] = [
      "id": .string(id), "code": .string(code), "value": .float(value), "unit": .string(unit),
      "comparator": limit, "date": .string(date),
    ]
    _ = try store.connection.query("""
      MATCH (p:Patient) MERGE (c:LoincCode {code: $code})
      MERGE (r:DiagnosticReport {resourceId: 'limits'}) SET r.title = 'Limits', r.effectiveDate = $date
      MERGE (p)-[:HAS_DIAGNOSTIC_REPORT]->(r)
      CREATE (p)-[:HAS_OBSERVATION]->(o:Observation {resourceId: $id, code: $code, display: $id, effectiveDate: $date,
        valueQuantity: $value, unit: $unit, comparator: $comparator})-[:CODED_BY]->(c), (r)-[:HAS_RESULT]->(o)
      """, parameters)
  }

  @Test func theAnamnesisRaisesNoFindingFromAnOpenLimit() throws {
    let store = try AnamnesisTests.store()
    func ldl(_ plan: JSONObject) -> JSONObject? {
      (plan["findings"] as? [JSONObject] ?? []).flatMap { $0["values"] as? [JSONObject] ?? [] }
        .first { $0["group"] as? String == "ldl" }
    }
    try Self.add(store, "t-ldl", "2089-1", 300, "mg/dL", "<", date: "2026-11-01")
    var plan = try store.anamnesisPlan(today: "2026-11-15")
    #expect(ldl(plan) == nil)
    let open = (plan["unjudged"] as? [JSONObject] ?? []).first { $0["name"] as? String == "LDL cholesterol" }
    #expect(open?["comparator"] as? String == "<")
    try Self.add(store, "t-ldl2", "2089-1", 300, "mg/dL", ">", date: "2026-11-02")
    plan = try store.anamnesisPlan(today: "2026-11-15")
    #expect(ldl(plan)?["trigger"] as? String == "high" && ldl(plan)?["comparator"] as? String == ">")
  }

  @Test func theLetterSaysThatAnOpenLimitCannotBeJudged() throws {
    let store = try AnamnesisTests.store()
    try Self.add(store, "Limit LDL", "2089-1", 300, "mg/dL", "<", date: "2026-11-01")
    let letter = try store.doctorLetter(.gp, today: "2026-11-15")
    #expect(letter.unjudged.map(\.display) == ["Limit LDL"])
    #expect(!letter.priorities.contains { $0.latest.display == "Limit LDL" })
    #expect(letter.markdown(language: .en, detail: .brief).contains("cannot be judged: Limit LDL"))
    #expect(letter.markdown(language: .de, detail: .full).contains("(nur Grenzwert, nicht beurteilbar)"))
  }

  /// Earlier versions took "<30" for 30 and stored the result: that one is not used.
  @Test func aStoredScoreFromALimitIsNotUsed() throws {
    let store = try AnamnesisTests.store()
    _ = try store.connection.query("""
      MATCH (o:Observation)-[:CODED_BY]->(c:LoincCode) WHERE c.code IN ['1920-8', '1742-6'] DETACH DELETE o
      """, [:])
    try Self.add(store, "t-ast", "1920-8", 60, "U/L", nil, date: "2026-11-01")
    try Self.add(store, "t-alt", "1742-6", 30, "U/L", "<", date: "2026-11-01")
    func hasFib4() throws -> Bool {
      let plan = try store.anamnesisPlan(today: "2026-11-15")
      return (plan["findings"] as? [JSONObject] ?? []).contains { $0["id"] as? String == "fib4" }
    }
    _ = try store.connection.query("""
      MATCH (p:Patient), (o:Observation {resourceId: 't-ast'}) MERGE (rs:RiskScore {id: 'fib4'})
      CREATE (p)-[:HAS_SCORE]->(s:ScoreResult {id: 't-fib4', value: 4.4, band: 'high', computedAt: '2026-11-02'})-[:OF]->(rs)
      CREATE (s)-[:FROM]->(o)
      """, [:])
    #expect(try hasFib4())
    _ = try store.connection.query("""
      MATCH (s:ScoreResult {id: 't-fib4'}), (o:Observation {resourceId: 't-alt'}) CREATE (s)-[:FROM]->(o)
      """, [:])
    #expect(try !hasFib4())
  }
}
