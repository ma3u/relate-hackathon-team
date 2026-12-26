import Foundation
import Relate

/// One thing a person's graph holds besides measured values: a sitting of the anamnesis or of a
/// protocol, or an assessment (what a reading concluded). This is the form in which the iPhone keeps
/// them and in which the iPhone and the Mac exchange them.
///
/// Both sides only add. An entry keeps its original time and source, so it has the same key, and an
/// answer the same id, on both devices. What is derived (scores, SNOMED CT codes, the early heart
/// disease answer from the family history) is not in it: storing the entry works it out again.
public struct HealthEntry: Codable, Sendable, Equatable, Identifiable {
  public struct Answer: Codable, Sendable, Equatable {
    public var codes: [String]
    public var text: String?
    /// The question as it was asked (anamnesis only: some name a date or a value).
    public var question: String?
    public var basedOn: [String]?
    public var findings: [String]?
    /// Where a prefilled protocol answer came from, and the value it rests on.
    public var prefilled: String?
    public var observation: String?
  }

  public struct Finding: Codable, Sendable, Equatable {
    public var kind: String
    public var severity: String
    public var title: String
    public var text: String
    /// Observation resourceIds and health risk ids.
    public var observations: [String]
    public var risks: [String]
  }

  public struct Assessment: Codable, Sendable, Equatable {
    public var title: String
    public var summary: String
    public var protocols: [String]
    public var findings: [Finding]
  }

  public let authored: String
  public let source: String
  /// `klarbefund-anamnesis` or a protocol id, with its answers by question key (linkId, or linkId@date).
  public var questionnaire: String?
  public var answers: [String: Answer]?
  public var assessment: Assessment?

  /// The same entry on both devices. Python writes UTC as +00:00, Swift as Z.
  public var id: String {
    let when = authored.replacingOccurrences(of: "+00:00", with: "Z")
    return "\(questionnaire ?? "assessment")|\(when)" + (assessment.map { "|\($0.title)" } ?? "")
  }

  /// Oldest first: an assessment is linked to the answers there were when it was made.
  public static func inOrder(_ entries: [HealthEntry]) -> [HealthEntry] {
    entries.sorted { ($0.authored.prefix(19), $0.assessment == nil ? 0 : 1, $0.id) < ($1.authored.prefix(19), $1.assessment == nil ? 0 : 1, $1.id) }
  }

  /// `entries` without the ones `known` has, each once.
  public static func missing(_ entries: [HealthEntry], in known: [HealthEntry]) -> [HealthEntry] {
    var seen = Set(known.map(\.id))
    return entries.filter { seen.insert($0.id).inserted }
  }

  // MARK: Making one

  /// A sitting of the anamnesis (`Anamnesis.questionnaireId`) or a protocol, from the answers in the
  /// form `storeAnamnesis` and `storeProtocol` take. Checked, so what is kept can be stored.
  public init(questionnaire: String, answers: JSONObject, source: String, authored: String? = nil) throws {
    self.questionnaire = questionnaire
    self.source = source
    self.authored = authored ?? ISO8601DateFormatter().string(from: Date())
    self.answers = answers.compactMapValues { value in
      let o = value as? JSONObject ?? ["codes": (value as? [String]) ?? (value as? String).map { [$0] } ?? []]
      let answer = Answer(
        codes: o["codes"] as? [String] ?? [], text: o.text("text"), question: o.text("question"),
        basedOn: o["basedOn"] as? [String], findings: o["findings"] as? [String],
        prefilled: o.text("prefilled"), observation: o.text("observation"))
      return answer.codes.isEmpty && answer.text == nil ? nil : answer
    }
    guard self.answers?.isEmpty == false else { throw HealthGraphError.invalid("no answers") }
    try check()
  }

  init(assessment: Assessment, source: String, authored: String) {
    self.assessment = assessment
    self.source = source
    self.authored = authored
  }

  init(questionnaire: String, answers: [String: Answer], source: String, authored: String) {
    self.questionnaire = questionnaire
    self.answers = answers
    self.source = source
    self.authored = authored
  }

  // MARK: Checking one

  /// Everything the store checks, without a store: known questions and answers, lengths, and no hidden
  /// characters or text written for an AI. An entry from the other device passes here before it is kept.
  public func check() throws {
    guard authored.range(of: #"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,9})?(Z|[+-]\d{2}:\d{2})$"#, options: .regularExpression) != nil
    else { throw HealthGraphError.invalid("authored: not a time") }
    guard try UntrustedText.check(source, field: "source", max: 40) != nil else {
      throw HealthGraphError.invalid("source: 1 to 40 characters")
    }
    if let assessment {
      guard questionnaire == nil, answers == nil else { throw HealthGraphError.invalid("answers or an assessment, not both") }
      _ = try Assessments.validate(Self.object(assessment))
    } else if let questionnaire, let answers, !answers.isEmpty {
      if questionnaire == Anamnesis.questionnaireId {
        guard try Anamnesis.validate(Self.object(answers)).count > 0 else { throw HealthGraphError.invalid("no answers") }
      } else {
        guard try Protocols.validate(questionnaire, Self.object(answers)).count > 0 else { throw HealthGraphError.invalid("no answers") }
      }
    } else {
      throw HealthGraphError.invalid("neither answers nor an assessment")
    }
  }

  static func object(_ answers: [String: Answer]) -> JSONObject {
    answers.mapValues { a in
      var o: JSONObject = ["codes": a.codes]
      o["text"] = a.text
      o["question"] = a.question
      o["basedOn"] = a.basedOn
      o["findings"] = a.findings
      o["prefilled"] = a.prefilled
      o["observation"] = a.observation
      return o
    }
  }

  static func object(_ a: Assessment) -> JSONObject {
    [
      "title": a.title, "summary": a.summary, "protocols": a.protocols,
      "findings": a.findings.map { f in
        ["kind": f.kind, "severity": f.severity, "title": f.title, "text": f.text,
         "observations": f.observations, "risks": f.risks] as JSONObject
      },
    ]
  }
}

/// What the iPhone posts to `/v1/analyses` and what the Mac answers.
public struct HealthEntryExchange: Codable, Sendable, Equatable {
  public static let path = "/v1/analyses"
  /// In the receiver's status: it takes and gives entries in this form.
  public static let version = 1

  public var version = Self.version
  public var entries: [HealthEntry]
  /// The answer only: how many the Mac stored, and how many it could not (a question it does not know).
  public var stored: Int?
  public var refused: Int?

  public init(entries: [HealthEntry], stored: Int? = nil, refused: Int? = nil) {
    self.entries = entries
    self.stored = stored
    self.refused = refused
  }

  /// Entries are read one by one: one this version cannot read does not hold up the others.
  public init(from decoder: Decoder) throws {
    let c = try decoder.container(keyedBy: CodingKeys.self)
    version = try c.decode(Int.self, forKey: .version)
    stored = try c.decodeIfPresent(Int.self, forKey: .stored)
    refused = try c.decodeIfPresent(Int.self, forKey: .refused)
    entries = try c.decode([Lenient].self, forKey: .entries).compactMap(\.entry)
  }

  private struct Lenient: Decodable {
    let entry: HealthEntry?
    init(from decoder: Decoder) throws { entry = try? HealthEntry(from: decoder) }
  }
}

extension Anamnesis {
  public static var questionnaireId: String { questionnaire.string("id") ?? "klarbefund-anamnesis" }
}

extension HealthStore {
  /// The person's node, with year of birth and sex if given: answers hang on it, also before the first report.
  public func ensurePatient(birthYear: Int? = nil, sex: String? = nil) throws {
    _ = try connection.query(
      """
      MERGE (p:Patient {id: $id})
      SET p.birthYear = coalesce($birthYear, p.birthYear), p.gender = coalesce($sex, p.gender)
      """,
      [
        "id": .string(try singlePatient()), "birthYear": birthYear.map { .int(Int64($0)) } ?? .null,
        "sex": sex.map(CypherValue.string) ?? .null,
      ])
  }

  /// Every sitting and assessment in the graph, oldest first. The answers' query is `RESPONSES` of
  /// health_graph/sync.py.
  public func entries() throws -> [HealthEntry] {
    let responses = try objects(
      """
      MATCH (r:QuestionnaireResponse)-[:HAS_ANSWER]->(a:Answer)
      WHERE a.derivedFrom IS NULL
      OPTIONAL MATCH (a)-[:BASED_ON]->(c:LoincCode)
      OPTIONAL MATCH (a)-[:PREFILLED_FROM]->(o:Observation)
      RETURN r.id AS id, r.authored AS authored, r.source AS source, r.protocol AS protocol,
             a.linkId AS linkId, a.context AS context, a.codes AS codes, a.text AS text, a.findings AS findings,
             a.question AS question, a.prefilled AS prefilled, collect(DISTINCT c.code) AS basedOn,
             collect(DISTINCT o.resourceId) AS observations
      """)
    var out: [HealthEntry] = []
    for (_, rows) in Dictionary(grouping: responses, by: { $0.string("id") ?? "" }) {
      guard let first = rows.first, let authored = first.string("authored") else { continue }
      let protocolId = first.text("protocol")
      var answers: [String: HealthEntry.Answer] = [:]
      for a in rows {
        guard let link = a.string("linkId") else { continue }
        var answer = HealthEntry.Answer(codes: a["codes"] as? [String] ?? [], text: a.text("text"))
        if protocolId == nil {
          answer.question = a.text("question")
          answer.basedOn = (a["basedOn"] as? [String] ?? []).sorted()
          answer.findings = a["findings"] as? [String] ?? []
        } else {
          answer.prefilled = a.text("prefilled")
          answer.observation = (a["observations"] as? [String])?.first
        }
        answers[a.text("context").map { "\(link)@\($0)" } ?? link] = answer
      }
      out.append(HealthEntry(
        questionnaire: protocolId ?? Anamnesis.questionnaireId, answers: answers,
        source: first.text("source") ?? "app", authored: authored))
    }

    var protocols: [String: [String]] = [:]
    for r in try objects(
      """
      MATCH (a:Assessment)-[:BASED_ON]->(r:QuestionnaireResponse)
      RETURN a.id AS id, collect(DISTINCT r.protocol) AS protocols
      """)
    { protocols[r.string("id") ?? ""] = (r["protocols"] as? [String] ?? []).sorted() }
    let sources = Dictionary(
      try objects("MATCH (a:Assessment) RETURN a.id AS id, a.source AS source").map { ($0.string("id") ?? "", $0.text("source")) },
      uniquingKeysWith: { a, _ in a })
    for (id, rows) in Dictionary(grouping: try objects(Cypher.assessmentList), by: { $0.string("id") ?? "" }) {
      guard let first = rows.first, let authored = first.string("authored") else { continue }
      let findings = rows.sorted { ($0["order"] as? Int ?? 0) < ($1["order"] as? Int ?? 0) }.map { f in
        HealthEntry.Finding(
          kind: f.string("kind") ?? "", severity: f.string("severity") ?? "info", title: f.string("finding") ?? "",
          text: f.string("text") ?? "", observations: (f["observations"] as? [String] ?? []).sorted(),
          risks: (f["risks"] as? [String] ?? []).sorted())
      }
      out.append(HealthEntry(
        assessment: .init(title: first.string("title") ?? "", summary: first.string("summary") ?? "",
                          protocols: protocols[id] ?? [], findings: findings),
        source: (sources[id] ?? nil) ?? "claude", authored: authored))
    }
    return HealthEntry.inOrder(out)
  }

  /// Stores the entries this graph does not have, each under its own time and source. Nothing here is
  /// changed or deleted. An entry this version cannot store (a question it does not know) is counted, not kept.
  @discardableResult
  public func merge(_ incoming: [HealthEntry]) throws -> (stored: Int, refused: Int) {
    let new = HealthEntry.inOrder(HealthEntry.missing(incoming, in: try entries()))
    guard !new.isEmpty else { return (0, 0) }
    try ensurePatient()
    var stored = 0, refused = 0
    for entry in new {
      do {
        try entry.check()
        if let assessment = entry.assessment {
          try storeAssessment(HealthEntry.object(assessment), source: entry.source, authored: entry.authored)
        } else if let id = entry.questionnaire, let answers = entry.answers {
          if id == Anamnesis.questionnaireId {
            _ = try storeAnamnesis(HealthEntry.object(answers), source: entry.source, authored: entry.authored)
          } else {
            _ = try storeProtocol(id, HealthEntry.object(answers), source: entry.source, authored: entry.authored)
          }
        }
        stored += 1
      } catch is HealthGraphError {
        refused += 1
      }
    }
    return (stored, refused)
  }
}
