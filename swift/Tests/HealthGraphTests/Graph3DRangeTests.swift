import Foundation
import Testing

@testable import HealthGraph

/// The 3D view marks a value against the lab's range only where a printed "<5" or ">90" settles it:
/// the cases of tests/test_graph3d.py. All values are made up.
@Suite struct Graph3DRangeTests {
  struct Case: Sendable {
    let value: Double, comparator: String?, low: Double?, high: Double?, out: Bool
  }

  static let cases: [Case] = [
    Case(value: 0.3, comparator: "<", low: nil, high: 0.1, out: false),  // anything below 0.3: nobody can tell
    Case(value: 0.05, comparator: "<", low: nil, high: 0.1, out: false),
    Case(value: 5, comparator: "<", low: 5, high: 30, out: true),
    Case(value: 5, comparator: "<", low: 10, high: 30, out: true),
    Case(value: 5, comparator: "<", low: 3, high: 30, out: false),
    Case(value: 0.6, comparator: "<", low: 0, high: 5, out: false),
    Case(value: 90, comparator: ">", low: nil, high: 90, out: true),
    Case(value: 90, comparator: ">", low: nil, high: 80, out: true),
    Case(value: 90, comparator: ">", low: 100, high: nil, out: false),
    Case(value: 90, comparator: ">", low: 60, high: nil, out: false),
    Case(value: 90, comparator: ">", low: 60, high: 120, out: false),
    Case(value: 90, comparator: ">=", low: nil, high: 80, out: true),
    Case(value: 5, comparator: "<=", low: 10, high: nil, out: true),
    Case(value: 5, comparator: "<=", low: 5, high: 30, out: false),  // exactly 5 is inside
    Case(value: 90, comparator: ">=", low: nil, high: 90, out: false),
    Case(value: 5, comparator: "<", low: -2, high: 10, out: false),
    Case(value: 0.3, comparator: nil, low: nil, high: 0.1, out: true),
    Case(value: 0.3, comparator: "", low: 0.5, high: nil, out: true),
    Case(value: 0.3, comparator: nil, low: 0.1, high: 0.5, out: false),
    Case(value: 5, comparator: "<", low: nil, high: nil, out: false),
  ]

  @Test(arguments: cases) func aBoundIsOnlyMarkedWhereItSettlesTheQuestion(_ c: Case) throws {
    var p: JSONObject = ["display": "Test", "valueQuantity": c.value, "unit": "g/L", "effectiveDate": "2026-09-04"]
    p["comparator"] = c.comparator
    p["referenceLow"] = c.low
    p["referenceHigh"] = c.high
    let page = Graph3D.build(nodes: [["id": 1, "label": "Observation", "p": p]], links: [])
    let node = try #require((page["nodes"] as? [JSONObject])?.first)
    #expect((node["out"] as? Int == 1) == c.out)
    #expect((node["d"] as? [String] ?? []).contains("Outside the lab's range") == c.out)
    #expect(node["cmp"] as? String == (c.comparator == "" ? nil : c.comparator))
  }
}
