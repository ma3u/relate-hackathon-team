import CryptoKit
import Foundation

/// One request and its answer between a phone and the paired computer, encrypted and proven with the
/// token from the QR code, inside TLS (issue #75, `docs/security/sealed-transfer.md`).
///
/// TLS rests on public-key cryptography: the certificate's elliptic curve and, on devices without
/// ML-KEM, the key exchange. The token does not: the QR code hands both sides the same 256 random bits
/// without the network. So whoever could forge the receiver's certificate still gets neither the token
/// (it is never sent) nor a value, and cannot answer in the receiver's name.
///
/// Only standard parts: HKDF-SHA256, HMAC-SHA256, AES-256-GCM. The same in C# (`SealedExchange.cs`) and
/// Kotlin (`SealedExchange.kt`); all three are tested against `fixtures/seal/vectors.json`.
public struct SealedExchange: Sendable {
  /// The request header that proves the token; on a response it marks a sealed body.
  public static let headerName = "X-Klarbefund-Seal"
  public static let sessionPath = "/v1/session"
  /// Nonce and tag that AES-GCM adds to a body.
  public static let overhead = 28

  /// The value of `headerName`: version, session, salt, tag.
  public let header: String
  /// Random and new for each request: the receiver takes each one once.
  public let salt: Data
  private let context: Data
  private let requestKey: SymmetricKey
  private let responseKey: SymmetricKey

  /// The phone's side: a request within the receiver's `session` (32 bytes from `sessionPath`).
  public init?(token: String, session: Data, method: String, path: String, report: String = "") {
    self.init(token: token, session: session, salt: Self.randomBytes(), method: method, path: path, report: report)
  }

  public enum Refusal: Error, Equatable, Sendable {
    /// Not a header of this version, or made with another token.
    case notProven
    /// Made for another session: the receiver has started anew since.
    case otherSession
  }

  /// The receiver's side: checks a request's header before anything else of it is read.
  public init(token: String, session: Data, header: String, method: String, path: String, report: String = "")
    throws(Refusal)
  {
    let parts = header.split(separator: ".", omittingEmptySubsequences: false).map(String.init)
    guard parts.count == 4, parts[0] == "1", let theirs = Self.decode(parts[1]), let salt = Self.decode(parts[2]),
      let tag = Self.decode(parts[3])
    else { throw .notProven }
    guard theirs == session else { throw .otherSession }
    guard let own = Self(token: token, session: session, salt: salt, method: method, path: path, report: report),
      HMAC<SHA256>.isValidAuthenticationCode(
        tag, authenticating: own.context, using: Self.key(token, session, salt, "head"))
    else { throw .notProven }
    self = own
  }

  init?(token: String, session: Data, salt: Data, method: String, path: String, report: String) {
    guard session.count == 32, salt.count == 32 else { return nil }
    context = Data("klarbefund seal 1\n\(method)\n\(path)\n\(report)\n".utf8)
    let tag = HMAC<SHA256>.authenticationCode(for: context, using: Self.key(token, session, salt, "head"))
    header = ["1", Self.encode(session), Self.encode(salt), Self.encode(Data(tag))].joined(separator: ".")
    self.salt = salt
    requestKey = Self.key(token, session, salt, "request")
    responseKey = Self.key(token, session, salt, "response")
  }

  public func sealRequest(_ body: Data) throws -> Data {
    try AES.GCM.seal(body, using: requestKey, authenticating: context).combined!
  }

  public func openRequest(_ sealed: Data) throws -> Data {
    try AES.GCM.open(AES.GCM.SealedBox(combined: sealed), using: requestKey, authenticating: context)
  }

  /// The status is authenticated too, so nobody can turn "could not be written" into "stored".
  public func sealResponse(_ body: Data, status: Int) throws -> Data {
    try AES.GCM.seal(body, using: responseKey, authenticating: context + Data("\(status)\n".utf8)).combined!
  }

  public func openResponse(_ sealed: Data, status: Int) throws -> Data {
    try AES.GCM.open(
      AES.GCM.SealedBox(combined: sealed), using: responseKey, authenticating: context + Data("\(status)\n".utf8))
  }

  // MARK: -

  private static func key(_ token: String, _ session: Data, _ salt: Data, _ use: String) -> SymmetricKey {
    HKDF<SHA256>.deriveKey(
      inputKeyMaterial: SymmetricKey(data: Data(token.utf8)), salt: session + salt,
      info: Data("klarbefund seal 1 \(use)".utf8), outputByteCount: 32)
  }

  /// 256 bits from the system's random number generator.
  public static func randomBytes() -> Data { SymmetricKey(size: .bits256).withUnsafeBytes { Data($0) } }

  /// base64url without padding.
  public static func encode(_ data: Data) -> String {
    data.base64EncodedString().replacingOccurrences(of: "+", with: "-").replacingOccurrences(of: "/", with: "_")
      .replacingOccurrences(of: "=", with: "")
  }

  /// 32 bytes from base64url, or nil.
  public static func decode(_ text: String) -> Data? {
    guard text.count == 43 else { return nil }
    let base64 = text.replacingOccurrences(of: "-", with: "+").replacingOccurrences(of: "_", with: "/") + "="
    return Data(base64Encoded: base64).flatMap { $0.count == 32 ? $0 : nil }
  }
}
