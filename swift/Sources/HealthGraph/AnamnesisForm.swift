import Foundation

/// What the Anamnesis screens on the Mac and the iPhone show and collect: what stands out in the
/// person's values with the questions it leaves (`anamnesisPlan`), and the protocols (`protocolPlan`),
/// prefilled from measured values, earlier answers and the year of birth. The views only draw it. Texts come in the
/// form's language; answers are kept by linkId and code, whatever language they were given in.
public struct AnamnesisForm: Sendable {
  public struct Option: Hashable, Sendable {
    public let code: String, label: String
  }

  public struct Question: Identifiable, Sendable {
    public var id: String { key }
    public let key: String
    public let linkId: String
    public let text: String
    public let options: [Option]
    public let multiple: Bool
    public let month: Bool
    /// Where a prefilled answer comes from, shown under the question.
    public var prefilled: String?
    var enableWhen: [String: [String]] = [:]
    var basedOn: [String] = []
    var findings: [String] = []
  }

  public struct ProtocolForm: Identifiable, Sendable {
    public let id: String
    public let name: String
    public let title: String?
    public let why: String?
    public let source: String?
    public let status: String
    public let answered: Bool
    public let items: [Question]
  }

  public private(set) var findings: [String] = []
  public private(set) var known: [String] = []
  public private(set) var questions: [Question] = []
  public private(set) var protocols: [ProtocolForm] = []

  private var choices: [String: Set<String>] = [:]
  private var texts: [String: String] = [:]
  /// The answers still as they were prefilled: where each came from, and the value it was read from.
  private var prefilledFrom: [String: Prefill] = [:]
  private struct Prefill { let text: String, observation: String? }

  public init() {}

  private static func slot(_ key: String, _ protocolId: String?) -> String { "\(protocolId ?? "plan")/\(key)" }

  // MARK: What is chosen (`p` nil: a question of the plan)

  public func choice(_ key: String, _ p: String?) -> Set<String> { choices[Self.slot(key, p)] ?? [] }
  public mutating func setChoice(_ key: String, _ p: String?, _ v: Set<String>) {
    choices[Self.slot(key, p)] = v
    prefilledFrom[Self.slot(key, p)] = nil  // changed by hand: no longer prefilled
  }
  public func words(_ key: String, _ p: String?) -> String { texts[Self.slot(key, p)] ?? "" }
  public mutating func setWords(_ key: String, _ p: String?, _ v: String) {
    let slot = Self.slot(key, p)
    if (texts[slot] ?? "") != v, choices[slot]?.isEmpty != false { prefilledFrom[slot] = nil }  // a month typed by hand
    texts[slot] = v
  }

  public var hasAnswers: Bool { questions.contains { !choice($0.key, nil).isEmpty || !words($0.key, nil).isEmpty } }
  public func hasAnswers(_ p: String) -> Bool {
    protocols.first { $0.id == p }?.items.contains { !choice($0.key, p).isEmpty || !words($0.key, p).isEmpty } ?? false
  }

  /// A protocol question applies when its enableWhen holds for the answers chosen so far.
  public func enabled(_ q: Question, in p: String) -> Bool {
    q.enableWhen.allSatisfy { link, wants in !choice(link, p).isDisjoint(with: wants) }
  }

  /// Answered questions leave the plan once the graph is read again.
  public mutating func clearPlanAnswers() {
    for q in questions {
      choices[Self.slot(q.key, nil)] = nil
      texts[Self.slot(q.key, nil)] = nil
    }
  }

  // MARK: Reading the graph

  /// What the form is filled from: decoded JSON that nothing changes, so it may cross threads.
  public struct Plans: @unchecked Sendable {
    let values: JSONObject
    let protocols: JSONObject
    let language: DoctorLetter.Language
  }

  /// The two plans of a store, in one read.
  public static func plans(of store: HealthStore, today: String? = nil, language: DoctorLetter.Language) throws
    -> Plans
  {
    let today = today ?? ISO8601DateFormatter.string(from: Date(), timeZone: .current, formatOptions: [.withFullDate])
    let person = try store.rows(cypher: "MATCH (p:Patient) RETURN p.birthYear AS y, p.gender AS g").first ?? [:]
    return Plans(
      values: try store.anamnesisPlan(today: today, language: language),
      protocols: try store.protocolPlan(
        today: today, birthYear: person["y"].flatMap { Int($0) },
        sex: person["g"].flatMap { $0.isEmpty ? nil : $0 }, language: language),
      language: language)
  }

  /// Fills the form. Answers in progress stay; a prefill fills what is empty and replaces an older prefill.
  public mutating func apply(_ plans: Plans) {
    let plan = plans.values, protocolPlan = plans.protocols, language = plans.language
    let de = language == .de
    func day(_ iso: String) -> String { de ? German.date(iso) : String(iso.prefix(10)) }

    findings = plan.objects("findings").map { f in
      let values = f.objects("values").map { v in
        let number = de ? Self.plain(v["value"]).replacingOccurrences(of: ".", with: ",") : Self.plain(v["value"])
        let value = (v.string("comparator") ?? "") + number
        return [v.string("display") ?? "", value, v.string("unit") ?? "", de ? "am" : "on", day(v.string("date") ?? "")]
          .joined(separator: " ")
      }
      let title = f.string("title") ?? ""
      return values.isEmpty ? title : "\(title): \(values.joined(separator: "; "))"
    }
    known = plan.objects("known").compactMap { $0.string("detail") }
      + plan.objects("skipped").compactMap { s in
        s.string("reason").map { reason in
          let link = s.string("linkId") ?? ""
          let key = s.string("key") ?? link
          let context = key.contains("@") ? String(key.split(separator: "@", maxSplits: 1)[1]) : nil
          return "\(Anamnesis.questionText(link, context: context, language: language) ?? link) (\(reason))"
        }
      }
    questions = plan.objects("questions").map { q in
      Question(
        key: q.string("key") ?? "", linkId: q.string("linkId") ?? "", text: q.string("text") ?? "",
        options: Self.options(q["options"]), multiple: (q["multiple"] as? Bool) ?? false, month: false,
        basedOn: q["basedOn"] as? [String] ?? [], findings: q["findings"] as? [String] ?? [])
    }
    protocols = protocolPlan.objects("protocols").map { p in
      let id = p.string("id") ?? ""
      let items: [Question] = p.objects("items").map { it in
        let link = it.string("linkId") ?? ""
        var q = Question(
          key: link, linkId: link, text: it.string("text") ?? link, options: Self.options(it["options"]),
          multiple: (it["multiple"] as? Bool) ?? false, month: it.string("type") == "month")
        if let when = it.object("enableWhen") {
          q.enableWhen = when.mapValues { ($0 as? [String]) ?? [($0 as? String) ?? ""] }
        }
        if let pre = it.object("prefilled") {
          let slot = Self.slot(link, id)
          q.prefilled = pre.string("text")
          let untouched = prefilledFrom[slot] != nil || (choices[slot] == nil && texts[slot] == nil)
          if untouched, let from = q.prefilled {
            if let code = pre.string("code") { choices[slot] = [code] }
            if let value = pre.string("value") { texts[slot] = value }
            prefilledFrom[slot] = Prefill(text: from, observation: pre.text("observation"))
          }
        }
        return q
      }
      let last = p.object("lastAnswered")
      let lastDay = last?.string("authored").map { String($0.prefix(10)) }
      let band = last?.string("band").map { de ? German.band(id, $0) ?? $0 : $0 }
      let prefilled = p["prefilled"] as? Int ?? 0
      let status: String
      if let lastDay {
        status = (de ? "Beantwortet am " : "Answered ") + day(lastDay) + (band.map { ", \($0)" } ?? "")
      } else if prefilled > 0 {
        status = de ? "\(prefilled) von \(items.count) vorausgefüllt" : "\(prefilled) of \(items.count) prefilled"
      } else {
        status = de ? "\(items.count) Fragen" : "\(items.count) questions"
      }
      let source = [p.string("source"), (p["year"] as? Int).map(String.init)].compactMap { $0 }.joined(separator: ", ")
      return ProtocolForm(
        id: id, name: p.string("name") ?? id, title: p.string("title"), why: p.string("why"),
        source: source.isEmpty ? nil : (de ? "Quelle: " : "Source: ") + source, status: status, answered: lastDay != nil,
        items: items)
    }
  }

  static func options(_ any: Any?) -> [Option] {
    (any as? [JSONObject] ?? []).compactMap { o in
      o.string("code").map { Option(code: $0, label: o.string("label") ?? $0) }
    }
  }

  static func plain(_ any: Any?) -> String {
    switch any {
    case let d as Double: d == d.rounded() ? String(Int(d)) : String(d)
    case let i as Int: String(i)
    case let s as String: s
    default: ""
    }
  }

  // MARK: What is stored

  /// The plan's answers as `storeAnamnesis` takes them. The question is stored as the anamnesis defines
  /// it (English), whatever language it was shown in; the letter translates it.
  public func planAnswers() -> JSONObject {
    var answers: JSONObject = [:]
    for q in questions {
      let codes = q.options.map(\.code).filter { choice(q.key, nil).contains($0) }
      let text = words(q.key, nil).trimmingCharacters(in: .whitespacesAndNewlines)
      if codes.isEmpty && text.isEmpty { continue }
      var a: JSONObject = ["codes": codes, "basedOn": q.basedOn, "findings": q.findings]
      if !text.isEmpty { a["text"] = text }
      answers[q.key] = a
    }
    return answers
  }

  /// One protocol's answers as `storeProtocol` takes them, prefilled ones with where they came from.
  public func protocolAnswers(_ id: String) -> JSONObject {
    var answers: JSONObject = [:]
    for q in protocols.first(where: { $0.id == id })?.items ?? [] where enabled(q, in: id) {
      let text = words(q.key, id).trimmingCharacters(in: .whitespacesAndNewlines)
      var a: JSONObject = [:]
      if q.month {
        if text.isEmpty { continue }
        a["text"] = text
      } else {
        let codes = q.options.map(\.code).filter { choice(q.key, id).contains($0) }
        if codes.isEmpty && text.isEmpty { continue }
        a["codes"] = codes
        if !text.isEmpty { a["text"] = text }
      }
      if let from = prefilledFrom[Self.slot(q.key, id)] {
        a["prefilled"] = from.text
        a["observation"] = from.observation
      }
      answers[q.linkId] = a
    }
    return answers
  }
}
