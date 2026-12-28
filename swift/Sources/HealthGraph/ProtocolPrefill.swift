import Foundation
import Relate

/// What the person's measured values answer in the protocols: the port of `facts()` and the measured
/// half of `prefill_value()` in health_graph/protocols.py. Each fact names the value and its date, so
/// the person can check it, and the observation it rests on.
///
/// A value printed as a limit ("<5") fills in no answer, and neither does a sugar value in the
/// diabetes range: whether diabetes was diagnosed is the person's to say.
struct MeasuredFacts {
  struct Fact {
    var value: Double
    /// The second number of a pair: the diastolic blood pressure.
    var second: Double?
    let text: String
    let observation: String?
    let date: String?
    /// From when on it holds: its date, or the first week of a mean.
    var since: String?
  }

  private(set) var bmi: Fact?
  private(set) var waist: Fact?
  private(set) var nonHDL: Fact?  // mg/dL
  private(set) var hba1c: Fact?  // percent
  private(set) var glucose: Fact?  // mg/dL, only without an HbA1c
  private(set) var glucoseEverHigh: Fact?  // 1 or 0
  private(set) var bloodPressure: Fact?  // mmHg
  private(set) var watchMinutes: Fact?  // a day
  private(set) var watchSleep: Fact?  // hours a night
  private let female: Bool

  /// One measured value as the store holds it, newest first.
  private struct Row {
    let id: String?, code: String, value: Double, comparator: String, unit: String, date: String
    var exact: Bool { !DoctorLetter.isLimit(comparator) }

    init?(_ r: JSONObject) {
      guard let code = r.string("code"), let value = Anamnesis.double(r["value"]) else { return nil }
      id = r.text("id")
      self.code = code
      self.value = value
      comparator = (r.string("comparator") ?? "").trimmingCharacters(in: .whitespaces)
      unit = r.string("unit") ?? ""
      date = r.string("date") ?? ""
    }
  }

  private static let hba1cCodes = ["4548-4", "17856-6", "59261-8"], glucoseCodes = ["1558-6", "2345-7"]
  private static let nonHDLCodes = ["43396-1", "70204-3"], totalCodes = ["2093-3", "14647-2"]
  private static let hdlCodes = ["2085-9", "14646-4"], waistCodes = ["8280-0", "56086-2"]
  private static let codes = hba1cCodes + glucoseCodes + nonHDLCodes + totalCodes + hdlCodes + waistCodes
    + ["39156-5", "29463-7", "8302-2", "8480-6", "8462-4"]

  init(_ store: HealthStore, today: String, sex: String?, german de: Bool) throws {
    female = sex?.lowercased() == "female"
    let rows = try store.objects(Cypher.protocolNewest, ["codes": .list(Self.codes.map(CypherValue.string))])
      .compactMap(Row.init)
    func all(_ codes: [String]) -> [Row] { rows.filter { codes.contains($0.code) } }
    func exact(_ codes: [String]) -> [Row] { all(codes).filter(\.exact) }
    func number(_ v: Double) -> String {
      let s = String(format: "%g", v)
      return de ? s.replacingOccurrences(of: ".", with: ",") : s
    }
    func on(_ iso: String) -> String { de ? "am \(German.date(iso))" : "on \(iso)" }
    func amount(_ r: Row) -> String { "\(r.comparator)\(number(r.value)) \(r.unit) \(on(r.date))" }
    func fact(_ value: Double, second: Double? = nil, _ r: Row, _ text: String) -> Fact {
      Fact(value: value, second: second, text: text, observation: r.id, date: r.date, since: r.date)
    }

    if let r = exact(["39156-5"]).first {
      bmi = fact(Self.tenth(r.value), r, "BMI \(number(r.value)) \(on(r.date))")
    } else if let w = exact(["29463-7"]).first, let h = exact(["8302-2"]).first, Self.unit(w.unit) == "kg",
      ["cm", "m"].contains(Self.unit(h.unit)), h.value > 0
    {
      let metres = Self.unit(h.unit) == "cm" ? h.value / 100 : h.value
      let value = Self.tenth(w.value / (metres * metres))
      bmi = fact(value, w, de
        ? "BMI \(number(value)) aus \(number(w.value)) kg \(on(w.date)) und \(number(h.value)) \(h.unit)"
        : "BMI \(number(value)) from \(number(w.value)) kg \(on(w.date)) and \(number(h.value)) \(h.unit)")
    }
    if let r = exact(Self.waistCodes).first, Self.unit(r.unit) == "cm" {
      waist = fact(r.value, r, "\(de ? "Taillenumfang" : "waist") \(number(r.value)) cm \(on(r.date))")
    }

    // Non-HDL: measured, else total minus HDL of the same day.
    if let r = exact(Self.nonHDLCodes).first, let mg = Self.mg(r.value, r.unit, perMmol: 38.67) {
      nonHDL = fact(mg.rounded(.toNearestOrEven), r, "\(de ? "Non-HDL-Cholesterin" : "non-HDL cholesterol") \(amount(r))")
    } else {
      let hdls = exact(Self.hdlCodes)
      for tc in exact(Self.totalCodes) {
        guard let hdl = hdls.first(where: { $0.date == tc.date }),
          let a = Self.mg(tc.value, tc.unit, perMmol: 38.67), let b = Self.mg(hdl.value, hdl.unit, perMmol: 38.67)
        else { continue }
        let values = de
          ? "Gesamtcholesterin \(number(tc.value)) minus HDL \(number(hdl.value)) \(tc.unit)"
          : "total \(number(tc.value)) minus HDL \(number(hdl.value)) \(tc.unit)"
        nonHDL = fact((a - b).rounded(.toNearestOrEven), tc, "\(values) \(on(tc.date))")
        break
      }
    }

    // Glucose: newest HbA1c, else glucose; and whether any value was ever high.
    let a1c = all(Self.hba1cCodes).compactMap { r in Self.percent(r.value, r.unit).map { (r, $0) } }
    let glu = all(Self.glucoseCodes).compactMap { r in Self.mg(r.value, r.unit, perMmol: 18.016).map { (r, $0) } }
    if let (r, percent) = a1c.first(where: { $0.0.exact }) {
      hba1c = fact(percent, r, "HbA1c \(amount(r))")
    } else if let (r, mg) = glu.first(where: { $0.0.exact }) {
      glucose = fact(mg.rounded(.toNearestOrEven), r, "\(de ? "Glukose" : "glucose") \(amount(r))")
    }
    let judged = a1c.map { ($0.0, "HbA1c", Self.reaches(5.7, $0.1, $0.0.comparator)) }
      + glu.map { ($0.0, de ? "Glukose" : "glucose", Self.reaches(100, $0.1, $0.0.comparator)) }
    if let (r, name, _) = judged.filter({ $0.2 == true }).max(by: { $0.0.date < $1.0.date }) {
      glucoseEverHigh = fact(1, r, "\(name) \(amount(r))")
    } else if let (r, _, _) = judged.first, judged.allSatisfy({ $0.2 == false }) {  // an open limit may hide a high value
      glucoseEverHigh = fact(0, r, de
        ? "alle \(judged.count) HbA1c- und Glukosewerte unter 5,7 % und 100 mg/dL"
        : "all \(judged.count) HbA1c and glucose values below 5.7 % and 100 mg/dL")
    }

    let diastolic = exact(["8462-4"])
    for s in exact(["8480-6"]) {
      guard let d = diastolic.first(where: { $0.date == s.date }) else { continue }
      bloodPressure = fact(s.value, second: d.value, s,
        "\(de ? "Blutdruck " : "")\(number(s.value))/\(number(d.value)) mmHg \(on(s.date))")
      break
    }

    let day = ISO8601DateFormatter()
    let since = day.date(from: today + "T00:00:00Z").map { String(day.string(from: $0 - 84 * 86_400).prefix(10)) }
    func watch(_ code: String, _ unit: String) throws -> Fact? {
      guard let since, let r = try store.objects(
        Cypher.protocolDeviceMean, ["code": .string(code), "since": .string(since)]).first,
        let weeks = Anamnesis.double(r["weeks"]), weeks >= 4, let mean = Anamnesis.double(r["mean"]), let last = r.string("last")
      else { return nil }
      let shown = String(format: "%.1f", mean), n = Int(weeks)
      let text = de
        ? "Apple Watch, Mittel \(shown.replacingOccurrences(of: ".", with: ",")) \(unit) über \(n) Wochen bis \(German.date(last))"
        : "Apple Watch, mean \(shown) \(unit) over \(n) weeks to \(last)"
      return Fact(value: Self.tenth(mean), text: text, observation: nil, date: last, since: r.string("first"))
    }
    watchMinutes = try watch("55411-3", de ? "min/Tag" : "min/d")
    watchSleep = try watch("93832-4", de ? "Std./Nacht" : "h/d")
  }

  /// The option a measured value answers, and the fact it was read from; nil when the person must say.
  func answer(_ prefill: String, protocolId: String) -> (code: String, fact: Fact)? {
    func band(_ fact: Fact?, times factor: Double = 1, _ cuts: [(Double, String)], else last: String) -> (String, Fact)? {
      fact.map { f in (cuts.first { f.value * factor < $0.0 }?.1 ?? last, f) }
    }
    switch prefill {
    case "bmi":
      return protocolId == "le8"
        ? band(bmi, [(25, "<25"), (30, "25-30"), (35, "30-35"), (40, "35-40")], else: "40+")
        : band(bmi, [(25, "<25"), (30.0001, "25-30")], else: ">30")
    case "waist":
      return waist.map { w in
        let (low, high) = female ? (80.0, 88.0) : (94.0, 102.0)
        return (w.value < low ? "small" : w.value <= high ? "medium" : "large", w)
      }
    case "watch_minutes":
      return band(watchMinutes, times: 7,
        [(1, "0"), (30, "1-29"), (60, "30-59"), (90, "60-89"), (120, "90-119"), (150, "120-149")], else: "150+")
    case "watch_daily30":  // below 30 the watch may miss everyday activity: ask
      return watchMinutes.flatMap { $0.value >= 30 ? ("yes", $0) : nil }
    case "watch_sleep":  // 10 hours and more score like 5 to under 6
      return band(watchSleep, [(4, "<4"), (5, "4-5"), (6, "5-6"), (7, "6-7"), (9, "7-9"), (10, "9-10")], else: "5-6")
    case "nonhdl":
      return band(nonHDL, [(130, "<130"), (160, "130-159"), (190, "160-189"), (220, "190-219")], else: "220+")
    case "glucose":
      if let hba1c { return hba1c.value >= 6.5 ? nil : (hba1c.value < 5.7 ? "normal" : "prediabetes", hba1c) }
      return glucose.flatMap { $0.value >= 126 ? nil : ($0.value < 100 ? "normal" : "prediabetes", $0) }
    case "glucose_ever_high":
      return glucoseEverHigh.map { ($0.value == 1 ? "yes" : "no", $0) }
    case "bp":
      return bloodPressure.flatMap { f in
        guard let d = f.second else { return nil }
        let s = f.value
        return (s >= 160 || d >= 100 ? "160+" : s >= 140 || d >= 90 ? "140-159"
          : s >= 130 || d >= 80 ? "130-139" : s >= 120 ? "120-129" : "<120", f)
      }
    default: return nil
    }
  }

  // MARK: Units and limits

  private static func tenth(_ v: Double) -> Double { (v * 10).rounded(.toNearestOrEven) / 10 }
  private static func unit(_ u: String) -> String { u.lowercased().replacingOccurrences(of: " ", with: "") }

  /// mg/dL from mg/dL or mmol/L; nil for a unit we do not know.
  private static func mg(_ value: Double, _ u: String, perMmol: Double) -> Double? {
    switch unit(u) {
    case "mg/dl": value
    case "mmol/l": value * perMmol
    default: nil
    }
  }

  private static func percent(_ value: Double, _ u: String) -> Double? {
    switch unit(u) {
    case "%", "%hb", "%{hb}": value
    case "mmol/mol": tenth(0.09148 * value + 2.152)  // IFCC to NGSP (DCCT) master equation
    default: nil
    }
  }

  /// Whether a value reaches `limit`, `bounds.judge(…, below_high=True)`; nil when "<" or ">" leaves it open.
  private static func reaches(_ limit: Double, _ value: Double, _ comparator: String) -> Bool? {
    switch comparator {
    case "<": value > limit ? nil : false
    case "<=", "≤": value >= limit ? nil : false
    case ">", ">=", "≥": value >= limit ? true : nil
    default: value >= limit
    }
  }
}
