import Foundation
import Testing

@testable import HealthGraph

@Suite("Sealed transfer with the pairing token")
struct SealedExchangeTests {
  struct Vector: Decodable {
    let token, session, salt, method, path, report, header, body, sealedBody, reply, sealedReply: String
    let status: Int
  }

  static let vectors: [Vector] = {
    let url = URL(fileURLWithPath: #filePath)
      .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
      .deletingLastPathComponent().appendingPathComponent("fixtures/seal/vectors.json")
    return try! JSONDecoder().decode([Vector].self, from: Data(contentsOf: url))
  }()

  static func bytes(_ text: String) -> Data {
    let base64 = text.replacingOccurrences(of: "-", with: "+").replacingOccurrences(of: "_", with: "/")
    return Data(base64Encoded: base64 + String(repeating: "=", count: (4 - base64.count % 4) % 4))!
  }

  /// The same bytes as the independent Python implementation (scripts/make_seal_vectors.py).
  @Test func matchesTheVectors() throws {
    #expect(Self.vectors.count == 3)
    for v in Self.vectors {
      let session = try #require(SealedExchange.decode(v.session))
      let phone = try #require(
        SealedExchange(
          token: v.token, session: session, salt: Self.bytes(v.salt), method: v.method, path: v.path, report: v.report))
      #expect(phone.header == v.header)
      let receiver = try SealedExchange(
        token: v.token, session: session, header: v.header, method: v.method, path: v.path, report: v.report)
      if !v.body.isEmpty { #expect(try receiver.openRequest(Self.bytes(v.sealedBody)) == Data(v.body.utf8)) }
      #expect(try phone.openResponse(Self.bytes(v.sealedReply), status: v.status) == Data(v.reply.utf8))
    }
  }

  @Test func refusesWhatWasChanged() throws {
    let session = SealedExchange.randomBytes()
    let phone = try #require(SealedExchange(token: "a", session: session, method: "POST", path: "/v1/record", report: "r"))
    func receive(token: String = "a", session s: Data? = nil, header: String? = nil, method: String = "POST",
      path: String = "/v1/record", report: String = "r") throws(SealedExchange.Refusal) -> SealedExchange
    {
      try SealedExchange(
        token: token, session: s ?? session, header: header ?? phone.header, method: method, path: path, report: report)
    }
    #expect(throws: SealedExchange.Refusal.notProven) { try receive(token: "b") }
    #expect(throws: SealedExchange.Refusal.otherSession) { try receive(session: SealedExchange.randomBytes()) }
    #expect(throws: SealedExchange.Refusal.notProven) { try receive(method: "GET") }
    #expect(throws: SealedExchange.Refusal.notProven) { try receive(path: "/v1/wearables") }
    #expect(throws: SealedExchange.Refusal.notProven) { try receive(report: "other") }
    for bad in ["", "1", "1...", "2" + phone.header.dropFirst(), phone.header + ".x"] {
      #expect(throws: SealedExchange.Refusal.notProven, "\(bad)") { try receive(header: bad) }
    }

    let receiver = try receive()
    let body = Data("values".utf8)
    var sealed = try phone.sealRequest(body)
    #expect(try receiver.openRequest(sealed) == body)
    #expect(sealed.count == body.count + SealedExchange.overhead)
    #expect(sealed.range(of: body) == nil)
    sealed[sealed.count - 1] ^= 1
    #expect(throws: (any Error).self) { try receiver.openRequest(sealed) }

    let reply = try receiver.sealResponse(body, status: 201)
    #expect(try phone.openResponse(reply, status: 201) == body)
    #expect(throws: (any Error).self) { try phone.openResponse(reply, status: 500) }  // another status
    #expect(throws: (any Error).self) { try phone.openRequest(reply) }  // another direction
    let next = try #require(SealedExchange(token: "a", session: session, method: "POST", path: "/v1/record", report: "r"))
    #expect(next.header != phone.header)
    #expect(throws: (any Error).self) { try next.openResponse(reply, status: 201) }  // an old answer
  }
}
