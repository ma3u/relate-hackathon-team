import Foundation

/// The phone's side of a transfer to the paired computer: asks for the receiver's session, seals the
/// request and accepts only an answer sealed with the same token (`SealedExchange`).
///
/// The networking stays with the caller (`send`), which also pins the certificate.
public struct SealedRequest: Sendable {
  public struct Reply: Sendable {
    public let status: Int
    /// Header names in lower case.
    public let headers: [String: String]
    public let body: Data
    public init(status: Int, headers: [String: String], body: Data) {
      self.status = status
      self.headers = headers
      self.body = body
    }
  }

  public enum Failure: Error, Equatable, Sendable {
    /// The other side did not prove that it knows the token. No value and no token was readable to it.
    case receiverNotProven
  }

  public typealias Send = @Sendable (
    _ method: String, _ path: String, _ headers: [String: String], _ body: Data?
  ) async throws -> Reply

  /// Returns the status, the opened body, and whether the exchange was sealed.
  ///
  /// `required` is true for a pairing code with `seal=1`, and for a pairing that has sealed before. Only
  /// without it may a receiver from before the seal (404 for the session) get the token, as until now.
  public static func perform(
    _ method: String, _ path: String, token: String, required: Bool, report: String = "", body: Data? = nil,
    send: Send
  ) async throws -> (status: Int, body: Data, sealed: Bool) {
    var headers = report.isEmpty ? [:] : ["X-Klarbefund-Report": report]
    let hello = try await send("GET", SealedExchange.sessionPath, [:], nil)
    if hello.status == 404, !required {
      headers["Authorization"] = "Bearer \(token)"
      let reply = try await send(method, path, headers, body)
      return (reply.status, reply.body, false)
    }
    guard hello.status == 200,
      let json = try? JSONSerialization.jsonObject(with: hello.body) as? [String: Any],
      let session = (json["session"] as? String).flatMap(SealedExchange.decode),
      let exchange = SealedExchange(token: token, session: session, method: method, path: path, report: report)
    else { throw Failure.receiverNotProven }

    headers[SealedExchange.headerName] = exchange.header
    let reply = try await send(method, path, headers, try body.map(exchange.sealRequest))
    if reply.headers[SealedExchange.headerName.lowercased()] == "1" {
      guard let opened = try? exchange.openResponse(reply.body, status: reply.status) else {
        throw Failure.receiverNotProven
      }
      return (reply.status, opened, true)
    }
    // Refused before the seal could be opened (an old code, a restart). Never a success.
    guard reply.status >= 400 else { throw Failure.receiverNotProven }
    return (reply.status, reply.body, false)
  }
}
