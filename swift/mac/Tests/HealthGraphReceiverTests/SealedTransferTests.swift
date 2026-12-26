import Foundation
import HealthGraph
import Testing

@testable import HealthGraphReceiver
import HealthGraphReceiverNIOSSL

/// The phone's code (`SealedRequest`) against the real receiver over TLS, and what a forger gets.
/// In the serialized suite: two receivers starting at once get in each other's way in the keychain.
extension ReceiverTests {
  /// What went over the wire, as whoever ends the TLS connection sees it.
  final class Wire: @unchecked Sendable {
    var sent: [(path: String, headers: [String: String], body: Data?)] = []
    func contains(_ text: String) -> Bool {
      sent.contains { r in
        r.headers.values.contains { $0.contains(text) } || (r.body?.range(of: Data(text.utf8)) != nil)
      }
    }
  }

  static func sender(_ session: URLSession, _ port: Int, _ wire: Wire) -> SealedRequest.Send {
    { method, path, headers, body in
      wire.sent.append((path, headers, body))
      var r = URLRequest(url: URL(string: "https://127.0.0.1:\(port)\(path)")!)
      r.httpMethod = method
      r.httpBody = body
      for (k, v) in headers { r.setValue(v, forHTTPHeaderField: k) }
      let (data, response) = try await session.data(for: r)
      let http = response as! HTTPURLResponse
      var received: [String: String] = [:]
      for (k, v) in http.allHeaderFields { received[(k as! String).lowercased()] = v as? String }
      return SealedRequest.Reply(status: http.statusCode, headers: received, body: data)
    }
  }

  @Test func recordWearablesAndStatus() async throws {
    let s = try Running.start()
    defer { s.server.stop() }
    let wire = Wire()
    let send = Self.sender(s.session, s.port, wire)
    let token = s.identity.token
    let bundle = try Data(contentsOf: golden)
    let record = try await SealedRequest.perform(
      "POST", "/v1/record", token: token, required: true, report: "3f2a-report-uuid", body: bundle, send: send)
    let json = try #require(try JSONSerialization.jsonObject(with: record.body) as? [String: Any])
    #expect(record.status == 201 && record.sealed && json["stored"] as? Int == 7)
    let weekly = try await SealedRequest.perform(
      "POST", "/v1/wearables", token: token, required: true, body: Data(contentsOf: wearables), send: send)
    #expect(weekly.status == 201 && weekly.sealed)
    let status = try await SealedRequest.perform("GET", "/v1/status", token: token, required: true, send: send)
    let counts = try #require(try JSONSerialization.jsonObject(with: status.body) as? [String: Any])
    #expect(status.status == 200 && counts["observations"] as? Int == 7 + 16)
    // Errors behind the token are sealed too.
    let bad = try await SealedRequest.perform(
      "POST", "/v1/record", token: token, required: true, body: Data("{}".utf8), send: send)
    #expect(bad.status == 400 && bad.sealed)
    #expect(wire.sent.count == 8)
    #expect(!wire.contains(token) && !wire.contains("resourceType"))
  }

  @Test func commandLineReceiverToo() async throws {
    let dir = try tempDir()
    let identity = try Identity.ensure(in: dir.appendingPathComponent("config"), host: "127.0.0.1")
    let core = ReceiverCore(store: dir.appendingPathComponent("health.rl"), token: identity.token, name: "cli") { _ in }
    let server = try NIOSSLReceiverServer(core: core, identity: identity)
    defer { server.stop() }
    let port = try server.start(host: "127.0.0.1", port: 0)
    let session = URLSession(configuration: .ephemeral, delegate: Pinning(identity.fingerprint), delegateQueue: nil)
    let status = try await SealedRequest.perform(
      "GET", "/v1/status", token: identity.token, required: true, send: Self.sender(session, port, Wire()))
    #expect(status.status == 200 && status.sealed)
  }

  @Test func anotherTokenIsRefused() async throws {
    let s = try Running.start()
    defer { s.server.stop() }
    let wire = Wire()
    let r = try await SealedRequest.perform(
      "GET", "/v1/status", token: "an-old-token", required: true, send: Self.sender(s.session, s.port, wire))
    #expect(r.status == 401 && !r.sealed && !wire.contains("an-old-token"))
  }

  /// The iPhone's answers go to the Mac and the Mac's come back, in one sealed exchange; unsealed, nothing does.
  @Test func analysesGoBothWaysAndOnlySealed() async throws {
    let s = try Running.start()
    defer { s.server.stop() }
    let wire = Wire()
    let send = Self.sender(s.session, s.port, wire)
    let token = s.identity.token
    let mac = try HealthEntry(
      questionnaire: "klarbefund-anamnesis", answers: ["smoking": "former"], source: "mac-app", authored: "2026-12-01T08:00:00Z")
    let phone = try HealthEntry(
      questionnaire: "klarbefund-anamnesis", answers: ["alcohol": "none"], source: "iphone-app", authored: "2026-12-02T08:00:00Z")
    do {
      let store = try HealthStore(path: s.store.path)
      try store.initSchema()
      try store.merge([mac])
    }
    func exchange(_ entries: [HealthEntry]) async throws -> HealthEntryExchange {
      let r = try await SealedRequest.perform(
        "POST", HealthEntryExchange.path, token: token, required: true,
        body: JSONEncoder().encode(HealthEntryExchange(entries: entries)), send: send)
      #expect(r.status == 200 && r.sealed)
      return try JSONDecoder().decode(HealthEntryExchange.self, from: r.body)
    }
    let first = try await exchange([phone])
    #expect(first.entries.map(\.id) == [mac.id] && first.entries.first?.answers?["smoking"]?.codes == ["former"])
    #expect(first.stored == 1 && first.refused == 0)
    let again = try await exchange([phone, mac])
    #expect(again.entries.isEmpty && again.stored == 0)
    #expect(!wire.contains(token) && !wire.contains("smoking") && !wire.contains("alcohol"))

    // A phone app from before the seal sends the token itself: it gets no answers for it.
    let (status, body) = try await s.call(
      "POST", HealthEntryExchange.path, body: JSONEncoder().encode(HealthEntryExchange(entries: [])), token: token)
    #expect(status == 401 && body["entries"] == nil)
    #expect(try await s.call("GET", "/v1/status", token: token).1["analyses"] as? Int == HealthEntryExchange.version)
    let bad = try await SealedRequest.perform(
      "POST", HealthEntryExchange.path, token: token, required: true, body: Data("{}".utf8), send: send)
    #expect(bad.status == 400 && bad.sealed)
  }

  /// A recorded request sent again, to the same receiver or after it has started anew, changes nothing.
  @Test func aRecordedRequestIsTakenOnce() throws {
    let store = try tempDir().appendingPathComponent("health.rl")
    func receiver() -> ReceiverCore { ReceiverCore(store: store, token: "t", name: "m") { _ in } }
    let core = receiver()
    let phone = try #require(
      SealedExchange(token: "t", session: core.session, method: "POST", path: "/v1/record", report: "r"))
    let request = ReceiverCore.Request(
      method: "POST", path: "/v1/record",
      headers: ["x-klarbefund-seal": phone.header, "x-klarbefund-report": "r"], remoteIP: "192.168.1.5",
      body: try phone.sealRequest(Data(contentsOf: golden)))
    var changed = request
    changed.headers["x-klarbefund-report"] = "other"
    #expect(core.respond(changed).status == 401)
    let first = core.respond(request)
    #expect(first.status == 201 && first.sealed)
    #expect(core.respond(request).status == 409)
    #expect(receiver().respond(request).status == 409)
  }

  @Test func theSessionIsForTheHomeNetworkOnly() {
    let core = ReceiverCore(store: URL(fileURLWithPath: "/nonexistent/health.rl"), token: "t", name: "m") { _ in }
    #expect(core.respond(.init(method: "GET", path: "/v1/session", remoteIP: "8.8.8.8")).status == 403)
    #expect(core.respond(.init(method: "GET", path: "/v1/session", remoteIP: "192.168.1.5")).status == 200)
  }

  /// Whoever could forge the certificate and end the TLS connection, but does not know the token.
  @Test func aForgerGetsNeitherTokenNorValuesAndIsNotBelieved() async throws {
    let answers: [(Int, [String: String], String)] = [
      (201, [:], #"{"stored":7}"#),
      (201, ["x-klarbefund-seal": "1"], #"{"stored":7}"#),
      (200, [:], ""),
    ]
    for (status, headers, body) in answers {
      let wire = Wire()
      await #expect(throws: SealedRequest.Failure.receiverNotProven) {
        try await SealedRequest.perform(
          "POST", "/v1/record", token: "the-token", required: false, body: Data("values".utf8)
        ) { _, path, headers2, body2 in
          wire.sent.append((path, headers2, body2))
          return path == "/v1/session"
            ? .init(
              status: 200, headers: [:],
              body: Data(#"{"session":"\#(SealedExchange.encode(SealedExchange.randomBytes()))"}"#.utf8))
            : .init(status: status, headers: headers, body: Data(body.utf8))
        }
      }
      #expect(wire.sent.count == 2 && !wire.contains("the-token") && !wire.contains("values"))
    }
  }

  /// "I am an old receiver" is believed only of a pairing that never sealed.
  @Test func noWayBackToSendingTheToken() async throws {
    let old: (Wire) -> SealedRequest.Send = { wire in
      { _, path, headers, body in
        wire.sent.append((path, headers, body))
        return .init(status: path == "/v1/session" ? 404 : 200, headers: [:], body: Data("{}".utf8))
      }
    }
    let wire = Wire()
    await #expect(throws: SealedRequest.Failure.receiverNotProven) {
      try await SealedRequest.perform("GET", "/v1/status", token: "the-token", required: true, send: old(wire))
    }
    #expect(wire.sent.count == 1 && !wire.contains("the-token"))
    let r = try await SealedRequest.perform("GET", "/v1/status", token: "the-token", required: false, send: old(wire))
    #expect(r.status == 200 && !r.sealed && wire.contains("the-token"))
  }
}
