import Foundation
import HealthGraph

/// What the receiver does with one request, without any networking, so it is
/// easy to test. Port of the Python receiver's handler: same paths, status
/// codes and JSON. All store access runs on one serial queue (one writer).
public final class ReceiverCore: @unchecked Sendable {
  public static let maxBody = 10 * 1024 * 1024
  /// The same body sealed (`SealedExchange`): what the server reads at most.
  static let maxWireBody = maxBody + SealedExchange.overhead

  public struct Request: Sendable {
    public var method: String
    public var path: String
    /// Header names in lower case.
    public var headers: [String: String]
    public var remoteIP: String?
    public var body: Data
    public init(method: String, path: String, headers: [String: String] = [:], remoteIP: String?,
      body: Data = Data())
    {
      self.method = method
      self.path = path
      self.headers = headers
      self.remoteIP = remoteIP
      self.body = body
    }
  }

  public struct Response: Sendable {
    public let status: Int
    public let body: Data
    /// The body is sealed with the pairing token, not JSON to read.
    public let sealed: Bool
    init(_ status: Int, sealed body: Data) {
      self.status = status
      self.body = body
      sealed = true
    }
    init(_ status: Int, body: Data) {
      self.status = status
      self.body = body
      sealed = false
    }
    init(_ status: Int, _ json: [String: Any]) {
      self.status = status
      sealed = false
      self.body = (try? JSONSerialization.data(withJSONObject: json, options: [.sortedKeys])) ?? Data("{}".utf8)
    }
  }

  public let store: URL
  let token: String
  let name: String
  let log: @Sendable (String) -> Void
  public let queue = DispatchQueue(label: "health-graph.receiver.store")
  /// New with each start: a request sealed for an earlier run is refused.
  let session = SealedExchange.randomBytes()
  /// The salts of this session's sealed requests, so a recorded one cannot be sent again. Only proven
  /// requests get here (32 bytes each). Used on `queue` alone.
  private var seenSalts: Set<Data> = []

  public init(store: URL, token: String, name: String, log: @escaping @Sendable (String) -> Void = { print($0) }) {
    self.store = store
    self.token = token
    self.name = name
    self.log = log
  }

  /// Runs the request on the store queue and calls back with the response.
  public func handle(_ request: Request, completion: @escaping @Sendable (Response) -> Void) {
    queue.async { completion(self.respond(request)) }
  }

  /// Synchronous: call only on `queue` (or in tests with nothing else running).
  public func respond(_ r: Request) -> Response {
    let ip = r.remoteIP ?? "?"
    let response = route(r)
    log("\(ip) \(r.method) \(r.path) \(response.status)")  // never log bodies
    return response
  }

  /// What the request head alone decides: an unknown path, a device outside the home network or a
  /// wrong token (sent, or proven by the seal) is refused here, before any of the body is read. The server calls this as soon as
  /// the head arrives and then throws the body away instead of holding it.
  public func refusal(method: String, path: String, headers: [String: String], remoteIP: String?) -> Response? {
    switch (method, path) {
    case ("GET", "/v1/status"), ("POST", "/v1/record"), ("POST", "/v1/wearables"), ("GET", SealedExchange.sessionPath),
      ("POST", HealthEntryExchange.path):
      guard Network.isPrivate(remoteIP) else {
        return Response(403, ["error": "only devices on your own network"])
      }
      if path == SealedExchange.sessionPath { return nil }  // random bytes, no secret
      do {
        if try exchange(method: method, path: path, headers: headers) != nil { return nil }
      } catch SealedExchange.Refusal.otherSession {
        return Response(409, ["error": "the receiver has started again, try again"])
      } catch {
        return Response(401, ["error": "scan the QR code again"])
      }
      // The one path that also gives values back: only to a phone that proves the token under the seal.
      guard path != HealthEntryExchange.path else {
        return Response(401, ["error": "a sealed request is required"])
      }
      guard Network.constantTimeEqual(headers["authorization"] ?? "", "Bearer \(token)") else {
        return Response(401, ["error": "scan the QR code again"])
      }
      return nil
    default:
      return Response(404, ["error": "not found"])
    }
  }

  /// The sealed exchange a request belongs to; nil for a phone app from before the seal, which sends
  /// the token itself.
  private func exchange(method: String, path: String, headers: [String: String]) throws -> SealedExchange? {
    guard let seal = headers[SealedExchange.headerName.lowercased()] else { return nil }
    return try SealedExchange(
      token: token, session: session, header: seal, method: method, path: path,
      report: headers["x-klarbefund-report"] ?? "")
  }

  /// Logs a request the server refused from its head alone (`refusal`), as `respond` logs the others.
  public func logRefused(_ method: String, _ path: String, _ remoteIP: String?, _ response: Response) {
    log("\(remoteIP ?? "?") \(method) \(path) \(response.status)")
  }

  private func route(_ r: Request) -> Response {
    if let refused = refusal(method: r.method, path: r.path, headers: r.headers, remoteIP: r.remoteIP) {
      return refused
    }
    if r.path == SealedExchange.sessionPath {
      return Response(200, ["session": SealedExchange.encode(session)])
    }
    guard let exchange = try? exchange(method: r.method, path: r.path, headers: r.headers) else {
      return r.method == "GET" ? status() : post(r)
    }
    guard seenSalts.insert(exchange.salt).inserted else {
      return Response(409, ["error": "this request was already received"])
    }
    var opened = r
    if r.method != "GET" {
      guard let body = try? exchange.openRequest(r.body) else {
        return Response(400, ["error": "the request was changed on its way"])
      }
      opened.body = body
    }
    let answer = r.method == "GET" ? status() : r.path == HealthEntryExchange.path ? exchangeEntries(opened) : post(opened)
    guard let sealed = try? exchange.sealResponse(answer.body, status: answer.status) else {
      return Response(500, ["error": "the answer could not be sealed"])
    }
    return Response(answer.status, sealed: sealed)
  }

  private func status() -> Response {
    var n = 0
    // A read-only open never creates a store.
    if FileManager.default.fileExists(atPath: store.path) {
      do {
        n = try HealthStore(path: store.path, readOnly: true).count("Observation")
      } catch {
        log("status failed: \(error)")
        return Response(503, ["error": "the graph is busy, try again"])
      }
    }
    return Response(200, [
      "name": name, "store": store.lastPathComponent, "observations": n, "analyses": HealthEntryExchange.version,
    ])
  }

  private func post(_ r: Request) -> Response {
    guard !r.body.isEmpty, r.body.count <= Self.maxBody else {
      return Response(r.body.isEmpty ? 400 : 413, ["error": "a FHIR Bundle up to 10 MB is required"])
    }
    guard let bundle = try? JSON.object(r.body) else { return Response(400, ["error": "not JSON"]) }
    guard bundle["resourceType"] as? String == "Bundle" else {
      return Response(400, ["error": "not a FHIR Bundle"])
    }
    return writing { try self.importBundle(bundle, r) }
  }

  /// Answers and assessments in both directions: stores what the phone has and this graph does not, and
  /// answers with what this graph has and the phone does not. Neither side changes or deletes anything.
  private func exchangeEntries(_ r: Request) -> Response {
    guard !r.body.isEmpty, r.body.count <= Self.maxBody else {
      return Response(r.body.isEmpty ? 400 : 413, ["error": "answers and assessments up to 10 MB are required"])
    }
    guard let sent = try? JSONDecoder().decode(HealthEntryExchange.self, from: r.body) else {
      return Response(400, ["error": "not a list of answers and assessments"])
    }
    return writing {
      let graph = try HealthStore(path: self.store.path)  // closed when this returns
      try graph.initSchema()
      let (stored, refused) = try graph.merge(sent.entries)
      let back = HealthEntry.missing(try graph.entries(), in: sent.entries)
      self.log("anamnesis and analyses: \(stored) from the phone, \(back.count) to the phone")
      let answer = HealthEntryExchange(entries: back, stored: stored, refused: refused)
      return Response(200, body: try JSONEncoder().encode(answer))
    }
  }

  private func writing(_ job: () throws -> Response) -> Response {
    for attempt in 0..<6 {  // another process (a CLI query, MCP) may hold the store
      do {
        return try job()
      } catch let error as HealthGraphError {
        return Response(400, ["error": error.description])
      } catch {
        let locked = ReceiverCore.isBusy(error)
        if locked && attempt < 5 {
          Thread.sleep(forTimeInterval: 0.5 * Double(attempt + 1))
          continue
        }
        log("import failed: \(error)")
        return Response(locked ? 503 : 500, ["error": "the graph could not be written, try again"])
      }
    }
    return Response(503, ["error": "the graph could not be written, try again"])
  }

  /// Another process has the store: "storage locked", or, while a read-only
  /// reader such as `relate serve --mcp` has it open, sometimes a bare
  /// "internal error" (seen Nov 12, 2026). Both pass when retried.
  public static func isBusy(_ error: Error) -> Bool {
    let text = "\(error)".lowercased()
    return text.contains("lock") || text.contains("internal error")
  }

  /// Runs `body`, retrying for a few seconds while another process has the store.
  public static func retrying<T>(_ body: () throws -> T) throws -> T {
    for attempt in 0..<5 {
      do { return try body() } catch where isBusy(error) {
        Thread.sleep(forTimeInterval: 0.5 * Double(attempt + 1))
      }
    }
    return try body()
  }

  private func importBundle(_ bundle: JSONObject, _ r: Request) throws -> Response {
    let graph = try HealthStore(path: store.path)  // closed when this returns
    try graph.initSchema()
    if r.path == "/v1/record" {
      let (stored, parsed) = try graph.receiveReport(bundle, reportId: r.headers["x-klarbefund-report"])
      log("report \(parsed.reportId): \(stored) values")
      return Response(201, [
        "stored": stored, "skipped": parsed.unmapped.map(\.json), "hubReady": parsed.hubReady,
      ])
    }
    let (stored, skipped) = try graph.receiveWearables(bundle)
    log("apple health: \(stored) weekly values")
    return Response(201, ["stored": stored, "skipped": skipped.map(\.json)])
  }
}
