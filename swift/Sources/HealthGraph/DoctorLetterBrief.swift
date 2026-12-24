import Foundation

/// The short letter: what a GP can take in within a seven-minute visit. The rules that pick and rank
/// its topics are stated in the letter itself, so the doctor can see why a value is red or yellow:
///
/// - Red: the newest value of a marker the knowledge layer ties to a health risk is outside a
///   guideline target (a risk-based range, e.g. ESC/EAS for LDL cholesterol), at most four.
/// - Yellow: the newest value is outside only a population reference interval or the lab's printed
///   range, at most three.
/// - Left out: values within their range, however they moved; a marker whose newest value is older than
///   18 months; printed bounds such as "<5" that the range does not settle.
///
/// One analyte is one topic in any unit: older values in another unit are converted where the
/// factor is fixed (mass units, the molar masses of cholesterol, triglycerides and glucose, 25-OH
/// vitamin D) and drawn in the newest value's unit; any other unit is left out of the chart.
extension DoctorLetter {
  public enum Detail: String, Sendable, CaseIterable {
    /// One page for a short visit: red and yellow topics, trend charts of the red ones, the questions.
    case brief
    /// Every section: the latest report, every trend, Apple Watch, sport, the whole anamnesis.
    case full
  }

  /// One topic of the short letter.
  public struct Priority: Sendable {
    public enum Level: String, Sendable { case red, yellow }

    /// One value of the analyte in the unit of the newest value.
    public struct Point: Sendable {
      public let date: String
      public let value: Double
      public let comparator: String?
      /// The unit it was printed in, when it was converted.
      public let convertedFrom: String?
      public let flag: Flag?
    }

    public let level: Level
    public let analyte: String
    public let display: String
    public let latest: LabValue
    /// Every value of the analyte, oldest first, in the newest value's unit.
    public let series: [Point]
    /// How far the newest value lies beyond the limit it crossed, relative to that limit.
    public let distance: Double

    public var outside: Int { series.filter { $0.flag == .high || $0.flag == .low }.count }
    public var change: Double? {
      guard series.count > 1, let a = series.first?.value, let b = series.last?.value, a != 0 else { return nil }
      return (b - a) / abs(a)
    }
  }

  static let redLimit = 4
  static let yellowLimit = 3
  static let staleDays = 548

  // MARK: Units

  static func normUnit(_ unit: String?) -> String {
    let u = (unit ?? "").replacingOccurrences(of: " ", with: "").lowercased()
      .replacingOccurrences(of: "µ", with: "u").replacingOccurrences(of: "μ", with: "u")
    let same = ["ug/ml": "mg/l", "ng/ml": "ug/l", "m[iu]/l": "miu/l", "u[iu]/ml": "miu/l", "uiu/ml": "miu/l",
                "pg/ml": "ng/l", "mm[hg]": "mmhg", "iu/l": "u/l", "[iu]/l": "u/l"]
    return same[u] ?? u
  }

  /// mg/dL per mmol/L.
  static let molar: [String: Double] = [
    "cholesterol-ldl": 38.67, "cholesterol-hdl": 38.67, "cholesterol-total": 38.67, "cholesterol-non-hdl": 38.67,
    "triglycerides": 88.57, "glucose": 18.016,
  ]
  /// Grams per litre for one of each.
  static let mass: [String: Double] = ["g/l": 1, "g/dl": 10, "mg/dl": 0.01, "mg/l": 0.001, "ug/l": 1e-6, "ng/l": 1e-9]

  /// `value` from one unit into another, or nil where the factor is not fixed (never guessed).
  static func convert(_ value: Double, from: String?, to: String?, analyte: String?) -> Double? {
    let u = normUnit(from), t = normUnit(to)
    if u == t { return value }
    if let a = mass[u], let b = mass[t] { return value * a / b }
    if (u, t) == ("ukat/l", "u/l") { return value * 60 }
    if (u, t) == ("u/l", "ukat/l") { return value / 60 }
    if analyte == "vitamin-d" {
      if (u, t) == ("nmol/l", "ug/l") { return value / 2.496 }
      if (u, t) == ("ug/l", "nmol/l") { return value * 2.496 }
    }
    if let analyte, let m = molar[analyte] {
      if (u, t) == ("mg/dl", "mmol/l") { return value / m }
      if (u, t) == ("mmol/l", "mg/dl") { return value * m }
    }
    return nil
  }

  // MARK: Ranking

  static func prioritize(
    _ values: [LabValue], ranges: [String: [Range]], analyteOf: [String: String], riskMarkers: Set<String>,
    sex: String?, today: String
  ) -> ([Priority], [String], [LabValue]) {
    var groups: [String: [LabValue]] = [:]
    for v in values where v.number != nil {
      groups[v.code.flatMap { analyteOf[$0] } ?? v.key, default: []].append(v)
    }
    let cutoff = addDays(today, -staleDays)
    var found: [Priority] = []
    var aside: [String] = []
    var open: [LabValue] = []
    for (analyte, vs) in groups {
      // The newest value; on one day, a judged one first.
      let sorted = vs.sorted { a, b in
        a.date != b.date ? a.date < b.date : (a.flag == nil ? 0 : 1) < (b.flag == nil ? 0 : 1)
      }
      if let last = sorted.last, last.isOpen, last.date >= cutoff { open.append(last) }
      guard let newest = sorted.last, let n = newest.number, newest.flag == .high || newest.flag == .low else { continue }
      if newest.date < cutoff {
        aside.append(newest.display)
        continue
      }
      let series: [Priority.Point] = sorted.compactMap { v in
        guard let x = v.number,
          let y = convert(x, from: v.unit, to: newest.unit, analyte: v.code.flatMap { analyteOf[$0] })
        else { return nil }
        let converted = normUnit(v.unit) == normUnit(newest.unit) ? nil : v.unit
        return Priority.Point(date: v.date, value: y, comparator: v.comparator, convertedFrom: converted, flag: v.flag)
      }
      let low = newest.flagByLab ? newest.labLow : newest.guideline?.low
      let high = newest.flagByLab ? newest.labHigh : newest.guideline?.high
      let limit = newest.flag == .high ? high : low
      let distance = limit.map { l in l == 0 ? 1 : abs(n - l) / abs(l) } ?? 0
      let red = !newest.flagByLab && newest.guideline?.basis == "guideline"
        && newest.code.map(riskMarkers.contains) == true
      found.append(Priority(
        level: red ? .red : .yellow, analyte: analyte, display: newest.display, latest: newest, series: series,
        distance: distance))
    }
    func order(_ a: Priority, _ b: Priority) -> Bool {
      if (a.outside > 1) != (b.outside > 1) { return a.outside > 1 }
      return a.distance != b.distance ? a.distance > b.distance : a.display < b.display
    }
    let reds = found.filter { $0.level == .red }.sorted(by: order)
    let yellows = found.filter { $0.level == .yellow }.sorted(by: order)
    let kept = Array(reds.prefix(redLimit)) + Array(yellows.prefix(yellowLimit))
    aside += reds.dropFirst(redLimit).map(\.display) + yellows.dropFirst(yellowLimit).map(\.display)
    return (kept, aside.sorted { $0.localizedCaseInsensitiveCompare($1) == .orderedAscending },
            open.sorted { $0.display.localizedCaseInsensitiveCompare($1.display) == .orderedAscending })
  }

  // MARK: Content

  func briefContent(_ language: Language) -> Content {
    let w = Words(language: language)
    let s = w.s
    let title = variant.riskId.map {
      s("Doctor's letter, short: \(w.risk($0, riskName ?? $0))", "Arztbrief, Kurzfassung: \(w.risk($0, riskName ?? $0))")
    } ?? s("Doctor's letter for my GP, short", "Arztbrief für die Hausarztpraxis, Kurzfassung")
    let subtitle = s(
      "Prepared by the patient with Klarbefund on \(w.date(date)) for a short visit: the most important first. A summary of my own records, not a medical assessment.",
      "Vom Patienten mit Klarbefund erstellt am \(w.date(date)) für einen kurzen Termin: das Wichtigste zuerst. Eine Zusammenstellung meiner eigenen Unterlagen, keine ärztliche Bewertung.")
    var meta: [(String, String)] = [
      (s("Year of birth", "Geburtsjahr"), birthYear.map(String.init) ?? s("not shared", "nicht angegeben")),
      (s("Sex / gender", "Geschlecht"), w.sex(sex)),
      (s("Records", "Unterlagen"), "\(reportCount) \(s("lab reports", "Laborbefunde")), \(valueCount) \(s("values", "Werte"))"),
    ]
    if let newest = trends.map(\.last.date).max() { meta.append((s("Newest lab value", "Neuester Laborwert"), w.date(newest))) }

    var sections: [Section] = []

    // 1. What to talk about
    var top: [Block] = []
    if priorities.isEmpty {
      top.append(.paragraph(s(
        "No value of the last 18 months lies outside its range.",
        "Kein Wert der letzten 18 Monate liegt außerhalb seines Bereichs."), note: false))
    } else {
      top.append(.table(
        [s("Priority", "Priorität"), s("Marker", "Messwert"), s("Newest value", "Neuester Wert"),
         s("Target or range", "Ziel oder Bereich"), s("Course", "Verlauf")],
        priorities.map { p in
          [Cell(w.level(p.level), level: p.level), Cell(p.display, strong: true),
           Cell("\(w.value(p.latest))\(w.arrow(p.latest)) (\(w.date(p.latest.date)))", strong: true),
           Cell(w.target(p.latest)), Cell(w.course(p))]
        }))
    }
    if !priorities.isEmpty {
      top.append(.paragraph(s(
        "Red: to discuss, outside a guideline target. Yellow: for information, outside a population or the lab's range.",
        "Rot: zu besprechen, außerhalb eines Leitlinienziels. Gelb: zur Kenntnis, außerhalb eines Bevölkerungs- oder Laborbereichs."),
        note: true))
    }
    if !setAside.isEmpty {
      top.append(.paragraph(s(
        "Also outside a range, not listed here (older than 18 months, or beyond the limit of seven topics): ",
        "Ebenfalls außerhalb eines Bereichs, hier nicht aufgeführt (älter als 18 Monate oder über sieben Themen hinaus): ")
        + setAside.joined(separator: ", ") + ".", note: true))
    }
    if !unjudged.isEmpty {
      top.append(.paragraph(s(
        "Printed only as a limit (< or >) that its range does not settle, cannot be judged: ",
        "Nur als Grenzwert (< oder >) angegeben, mit dem Bereich nicht beurteilbar: ")
        + unjudged.map { "\($0.display) \(w.value($0)) (\(w.date($0.date)))" }.joined(separator: ", ") + ".", note: true))
    }
    sections.append(Section(title: s("What I would like to discuss", "Worüber ich sprechen möchte"), blocks: top))

    // 2. Trend charts of the red topics
    let reds = priorities.filter { $0.level == .red && !$0.series.isEmpty }
    if !reds.isEmpty {
      var charts: [Block] = [.svg(reds.map { chart($0, w) })]
      let converted = reds.flatMap { p in p.series.compactMap(\.convertedFrom).map { ($0, p.latest.unit ?? "") } }
      if let (from, to) = converted.first {
        charts.append(.paragraph(s(
          "Open circles: values printed in another unit (e.g. \(from)), converted into \(to) with a fixed factor.",
          "Offene Kreise: Werte, die in einer anderen Einheit gedruckt waren (z. B. \(from)), mit festem Faktor in \(to) umgerechnet."),
          note: true))
      }
      charts.append(.paragraph(s(
        "Green: optimal; yellow: within the guideline target but not optimal; red: outside the guideline target. Source under each chart.",
        "Grün: optimal; gelb: im Leitlinienziel, aber nicht optimal; rot: außerhalb des Leitlinienziels. Quelle unter jeder Grafik."),
        note: true))
      sections.append(Section(title: s("Course of the red values", "Verlauf der roten Werte"), blocks: charts))
    }

    // 3. Questions: one per group of red topics, one for the yellow ones
    var asks: [String] = []
    var byGroup: [(String, [Priority])] = []
    for p in reds {
      let g = p.latest.guideline?.group ?? p.analyte
      if let i = byGroup.firstIndex(where: { $0.0 == g }) { byGroup[i].1.append(p) } else { byGroup.append((g, [p])) }
    }
    for (_, ps) in byGroup {
      let names = ps.map(\.display).joined(separator: ", ")
      asks.append(ps.count == 1
        ? s("\(names) is outside the guideline target. What does it mean for me, and what is the next step?",
            "\(names) liegt außerhalb des Leitlinienziels. Was bedeutet das für mich, und was ist der nächste Schritt?")
        : s("\(names) are outside their guideline targets. What do they mean for me, and what is the next step?",
            "\(names) liegen außerhalb der Leitlinienziele. Was bedeuten sie für mich, und was ist der nächste Schritt?"))
    }
    if priorities.contains(where: { $0.level == .yellow }) {
      asks.append(s("Do the yellow values matter, or can they wait until the next check?",
                    "Sind die gelben Werte von Bedeutung, oder können sie bis zur nächsten Kontrolle warten?"))
    }
    if !asks.isEmpty {
      sections.append(Section(title: s("My questions", "Meine Fragen"), blocks: [.list(asks, ordered: true)]))
    }

    // 4. Risk factors from the anamnesis, in my own words
    var said: Set<String> = []
    let risky = Array(answers.filter { $0.riskFactor && said.insert(w.labels($0).joined(separator: ",")).inserted }.prefix(5))
    let factors = risky.map { a -> String in
      var line = "\(w.question(a)) \(w.labels(a).joined(separator: ", "))"
      if let p = a.protocolId.flatMap({ w.protocolName($0, a.protocolName) }) { line = "\(p): " + line }
      if let t = a.text, !t.isEmpty { line += s(" (“\(t)”)", " („\(t)“)") }
      return line
    }
    if !factors.isEmpty {
      var blocks: [Block] = [.list(factors, ordered: false)]
      let used = w.protocolSources(risky.compactMap(\.protocolId))
      if !used.isEmpty {
        blocks.append(.paragraph(s("Sources of the questionnaires:", "Quellen der Fragebögen:"), note: true))
        blocks.append(.links(used))
      }
      sections.append(Section(title: s("Risk factors from my anamnesis", "Risikofaktoren aus meiner Anamnese"),
                              blocks: blocks))
    }

    let footer = s(
      "How the topics are chosen: red, the newest value of a marker tied to a health risk is outside a guideline target; yellow, it is outside only a population reference interval or the lab's printed range; values within their range and values older than 18 months are left out. Every value is quoted from its paper report and can be checked there; the full letter with every value is in Klarbefund. Not a diagnosis and not medical advice. Prepared with Klarbefund, on the patient's own device.",
      "Wie die Themen gewählt sind: rot, der neueste Wert eines Markers für ein Gesundheitsrisiko liegt außerhalb eines Leitlinienziels; gelb, er liegt nur außerhalb eines Bevölkerungs-Referenzbereichs oder des Laborbereichs; Werte im Bereich und Werte älter als 18 Monate fehlen. Jeder Wert ist aus seinem Papierbefund übernommen und dort nachprüfbar; die ausführliche Fassung mit allen Werten liegt in Klarbefund. Keine Diagnose und keine medizinische Beratung. Erstellt mit Klarbefund, auf dem eigenen Gerät des Patienten.")
    return Content(title: title, subtitle: subtitle, meta: meta, sections: sections, footer: footer)
  }

  // MARK: Chart

  /// A small trend chart: the values in the newest value's unit over time, on the guideline target
  /// (red beyond it) and the optimal range (green), yellow between. Inline SVG, nothing loaded.
  func chart(_ p: Priority, _ w: Words) -> String {
    let width = 340.0, height = 168.0
    let left = 12.0, right = 112.0, top = 30.0, bottom = 26.0
    let g = p.latest.guideline
    let bounds = [g?.low, g?.high, g?.optimalLow, g?.optimalHigh].compactMap { $0 }
    let ys = p.series.map(\.value) + bounds
    var lo = ys.min() ?? 0, hi = ys.max() ?? 1
    let span = max(hi - lo, abs(hi) * 0.2, 1e-9)
    lo = max(lo >= 0 ? 0 : -.infinity, lo - span * 0.18)
    hi += span * 0.18
    let plotW = width - left - right, plotH = height - top - bottom
    func y(_ v: Double) -> Double { top + plotH * (1 - (v - lo) / (hi - lo)) }
    let days = p.series.map { Self.dayNumber($0.date) }
    let d0 = days.min() ?? 0, d1 = days.max() ?? 0
    func x(_ d: Double) -> Double { d1 > d0 ? left + plotW * (d - d0) / (d1 - d0) : left + plotW / 2 }

    // Zones: red outside the target, yellow inside it but outside the optimal range, green optimal.
    func zone(_ v: Double) -> String {
      if let l = g?.low, v < l { return "#f6d5d3" }
      if let h = g?.high, v > h { return "#f6d5d3" }
      if let l = g?.optimalLow, v < l { return "#fbedc4" }
      if let h = g?.optimalHigh, v > h { return "#fbedc4" }
      return "#d9eedb"
    }
    let cuts = ([lo, hi] + bounds.filter { $0 > lo && $0 < hi }).sorted()
    var svg = [
      "<svg class=\"chart\" viewBox=\"0 0 \(Int(width)) \(Int(height))\" role=\"img\" aria-label=\"\(Self.escape(p.display))\">",
      "<text x=\"\(left)\" y=\"13\" class=\"ct\">\(Self.escape(p.display)) (\(Self.escape(p.latest.unit ?? "")))</text>",
    ]
    if g != nil {
      for (a, b) in zip(cuts, cuts.dropFirst()) {
        svg.append("<rect x=\"\(f(left))\" y=\"\(f(y(b)))\" width=\"\(f(plotW))\" height=\"\(f(y(a) - y(b)))\" fill=\"\(zone((a + b) / 2))\"/>")
      }
    }
    // The bounds, labelled at the right.
    var labels: [(Double, String, Bool)] = []
    if let l = g?.low { labels.append((l, w.s("target ≥ ", "Ziel ≥ ") + w.number(l), true)) }
    if let h = g?.high { labels.append((h, w.s("target ≤ ", "Ziel ≤ ") + w.number(h), true)) }
    if let l = g?.optimalLow, l != g?.low { labels.append((l, w.s("optimal ≥ ", "optimal ≥ ") + w.number(l), false)) }
    if let h = g?.optimalHigh, h != g?.high { labels.append((h, w.s("optimal ≤ ", "optimal ≤ ") + w.number(h), false)) }
    var lastY = -100.0
    for (v, text, target) in labels.sorted(by: { $0.0 > $1.0 }) where v > lo && v < hi {
      let ly = max(y(v) + 3.5, lastY + 11)
      lastY = ly
      svg.append("<line x1=\"\(f(left))\" x2=\"\(f(left + plotW))\" y1=\"\(f(y(v)))\" y2=\"\(f(y(v)))\" class=\"\(target ? "tl" : "ol")\"/>")
      svg.append("<text x=\"\(f(left + plotW + 4))\" y=\"\(f(ly))\" class=\"cl\">\(Self.escape(text))</text>")
    }
    // The values.
    let pts = zip(p.series, days).map { (x($0.1), y($0.0.value), $0.0) }
    if pts.count > 1 {
      svg.append("<polyline class=\"cv\" points=\"" + pts.map { "\(f($0.0)),\(f($0.1))" }.joined(separator: " ") + "\"/>")
    }
    for (px, py, point) in pts {
      let open = point.convertedFrom != nil || point.comparator != nil
      svg.append("<circle cx=\"\(f(px))\" cy=\"\(f(py))\" r=\"3.6\" class=\"\(open ? "po" : "pf")\"/>")
    }
    // The newest value and the first and last dates.
    if let (px, py, point) = pts.last {
      let text = (point.comparator ?? "") + w.number(Self.rounded(point.value, like: p.latest.value))
      svg.append("<text x=\"\(f(min(px, left + plotW - 2)))\" y=\"\(f(max(py - 8, top - 4)))\" class=\"cn\" text-anchor=\"end\">\(Self.escape(text))</text>")
    }
    let axisY = height - 8
    if let first = p.series.first {
      svg.append("<text x=\"\(f(left))\" y=\"\(f(axisY))\" class=\"cd\">\(Self.escape(w.date(first.date)))</text>")
    }
    if p.series.count > 1, let last = p.series.last {
      svg.append("<text x=\"\(f(left + plotW))\" y=\"\(f(axisY))\" class=\"cd\" text-anchor=\"end\">\(Self.escape(w.date(last.date)))</text>")
    }
    svg.append("</svg>")
    let source = g.map { Self.shortSource($0.source) } ?? ""
    return "<figure>" + svg.joined() + "<figcaption>\(Self.escape(source))</figcaption></figure>"
  }

  func f(_ v: Double) -> String { String(format: "%.1f", v) }

  static func dayNumber(_ iso: String) -> Double {
    let f = DateFormatter()
    f.locale = Locale(identifier: "en_US_POSIX")
    f.timeZone = TimeZone(identifier: "UTC")
    f.dateFormat = "yyyy-MM-dd"
    return (f.date(from: String(iso.prefix(10)))?.timeIntervalSince1970 ?? 0) / 86_400
  }

  /// A converted value with as many decimals as the newest printed one.
  static func rounded(_ v: Double, like printed: String) -> Double {
    let decimals = printed.split(separator: ".").dropFirst().first.map(\.count) ?? 0
    let p = pow(10, Double(min(decimals, 3)))
    return (v * p).rounded() / p
  }

  /// "ESC/EAS 2019 dyslipidaemia guidelines (Mach et al., …)" → its name before the citation.
  static func shortSource(_ s: String) -> String {
    var out = s
    if let i = out.range(of: " (") { out = String(out[..<i.lowerBound]) }
    if let i = out.range(of: ", ") { out = String(out[..<i.lowerBound]) }
    return out
  }
}

extension DoctorLetter.Words {
  func level(_ l: DoctorLetter.Priority.Level) -> String {
    l == .red ? s("Red", "Rot") : s("Yellow", "Gelb")
  }

  /// The target the newest value was judged against: the guideline's (and its optimal range), else the lab's.
  func target(_ v: DoctorLetter.LabValue) -> String {
    if !v.flagByLab, let g = v.guideline, let b = bounds(g.low, g.high, unit: g.unit) {
      var out = b
      if let o = bounds(g.optimalLow, g.optimalHigh, unit: nil), g.optimalLow != g.low || g.optimalHigh != g.high {
        out += s(", optimal \(o)", ", optimal \(o)")
      }
      return out + " (\(DoctorLetter.shortSource(g.source)))"
    }
    return labRange(v) + s(" (lab)", " (Labor)")
  }

  /// "03.2025" or "2025-03".
  func month(_ iso: String) -> String {
    let p = iso.prefix(10).split(separator: "-")
    guard p.count >= 2 else { return String(iso) }
    return language == .de ? "\(p[1]).\(p[0])" : "\(p[0])-\(p[1])"
  }

  /// "4 of 4 outside since 03.2025 · −4 %", or "one value".
  func course(_ p: DoctorLetter.Priority) -> String {
    guard p.series.count > 1, let first = p.series.first else { return s("one value", "ein Wert") }
    var out = s("\(p.outside) of \(p.series.count) outside since \(month(first.date))",
                "\(p.outside) von \(p.series.count) außerhalb seit \(month(first.date))")
    if let c = p.change {
      let pct = Int((c * 100).rounded())
      out += " · \(pct > 0 ? "+" : pct < 0 ? "−" : "±")\(abs(pct)) %"
    }
    return out
  }
}
