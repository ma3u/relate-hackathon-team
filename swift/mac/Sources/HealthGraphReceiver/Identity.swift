import CryptoKit
import Foundation
import Security
import SwiftASN1

/// Where an identity's three items live: `cert.pem`, `key.pem` and `token`.
///
/// Files by default (`FileIdentityStorage`, the command-line receiver and the Python one);
/// Klarbefund for Mac keeps them in its keychain instead, so the private key and the token
/// are never plain files.
public protocol IdentityStorage {
  func read(_ name: String) throws -> Data?
  func write(_ name: String, _ data: Data) throws
  func remove(_ name: String) throws
}

/// The identity as files in one folder, readable only by this user (0700, files 0600).
public struct FileIdentityStorage: IdentityStorage {
  public let directory: URL
  public init(_ directory: URL) { self.directory = directory }

  public func read(_ name: String) throws -> Data? {
    let url = directory.appendingPathComponent(name)
    return FileManager.default.fileExists(atPath: url.path) ? try Data(contentsOf: url) : nil
  }

  public func write(_ name: String, _ data: Data) throws {
    try FileManager.default.createDirectory(
      at: directory, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
    let url = directory.appendingPathComponent(name)
    try? FileManager.default.removeItem(at: url)
    guard FileManager.default.createFile(atPath: url.path, contents: data, attributes: [.posixPermissions: 0o600])
    else { throw CocoaError(.fileWriteUnknown, userInfo: [NSFilePathErrorKey: url.path]) }
  }

  public func remove(_ name: String) throws {
    let url = directory.appendingPathComponent(name)
    if FileManager.default.fileExists(atPath: url.path) { try FileManager.default.removeItem(at: url) }
  }
}

/// The receiver's TLS certificate, key and pairing token.
///
/// Same files and format as the Python receiver (`~/.config/relate-health-graph`:
/// cert.pem, key.pem, token), so a phone paired with either keeps working.
public struct Identity: Sendable {
  public static let names = ["cert.pem", "key.pem", "token"]

  public let certificatePEM: String
  public let keyPEM: String
  public let token: String
  /// SHA-256 of the certificate (DER), hex. The QR code carries it; the app pins it.
  public let fingerprint: String
  /// False for a pairing made before issue #75, whose certificate is on the 256-bit curve P-256. It keeps
  /// working; the apps ask for a new pairing code, which makes a P-384 certificate.
  public let isP384: Bool

  public static var defaultDirectory: URL {
    if let home = ProcessInfo.processInfo.environment["RELATE_HEALTH_HOME"] {
      return URL(fileURLWithPath: home)
    }
    return FileManager.default.homeDirectoryForCurrentUser
      .appendingPathComponent(".config/relate-health-graph")
  }

  /// The identity in the files of `dir`, making what is missing.
  public static func ensure(in dir: URL = defaultDirectory, rotate: Bool = false, host: String)
    throws -> Identity
  {
    try ensure(storage: FileIdentityStorage(dir), rotate: rotate, host: host)
  }

  /// Loads the identity, making what is missing. A certificate Apple's TLS would
  /// refuse (not X.509 v3, not a named P-384 or P-256 key) is replaced. `rotate` makes a
  /// new token, so phones paired before must scan again; a P-256 certificate then goes too.
  public static func ensure(storage: IdentityStorage, rotate: Bool = false, host: String) throws -> Identity {
    func text(_ name: String) throws -> String? {
      try storage.read(name).map { String(decoding: $0, as: UTF8.self) }
    }
    var cert = try text("cert.pem")
    var key = try text("key.pem")
    let old = key.flatMap(ReceiverKey.init(pem:))
    if !certificateIsUsable(pem: cert, key: old) || (rotate && old?.isP384 != true) {
      let made = try makeCertificate(lanAddress: host)
      try storage.write("key.pem", Data(made.key.utf8))
      try storage.write("cert.pem", Data(made.cert.utf8))
      (cert, key) = (made.cert, made.key)
    }
    var token = try text("token")?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
    if rotate || token.isEmpty {
      token = newToken()
      try storage.write("token", Data(token.utf8))
    }
    guard let cert, let key, let receiverKey = ReceiverKey(pem: key) else {
      throw CocoaError(.fileReadCorruptFile)
    }
    let der = try PEMDocument(pemString: cert).derBytes
    let fingerprint = SHA256.hash(data: der).map { String(format: "%02x", $0) }.joined()
    return Identity(certificatePEM: cert, keyPEM: key, token: token, fingerprint: fingerprint, isP384: receiverKey.isP384)
  }

  /// Removes the certificate, key and token, so the next `ensure` makes a new identity
  /// (a new fingerprint and token: every phone paired before must scan again).
  public static func forget(storage: IdentityStorage) throws {
    for name in names { try storage.remove(name) }
  }

  /// X.509 v3 with a named-curve key, which is what Apple's TLS stack accepts, and exactly `key`'s.
  static func certificateIsUsable(pem: String?, key privateKey: ReceiverKey?) -> Bool {
    guard let pem, let privateKey,
      let der = try? PEMDocument(pemString: pem).derBytes,
      let cert = SecCertificateCreateWithData(nil, Data(der) as CFData),
      let key = SecCertificateCopyKey(cert),
      let publicKey = SecKeyCopyExternalRepresentation(key, nil) as Data?
    else { return false }
    return publicKey == privateKey.publicX963 && DER.isVersion3(der)
  }

  /// A self-signed P-384 certificate for TLS server authentication, written as
  /// DER by hand and signed with CryptoKit: no crypto library is bundled.
  /// (The tests pass a P-256 key to make a pairing from before issue #75.)
  static func makeCertificate(
    lanAddress: String, key privateKey: ReceiverKey = .p384(P384.Signing.PrivateKey())
  ) throws -> (cert: String, key: String) {
    let host = ProcessInfo.processInfo.hostName.split(separator: ".").first.map(String.init) ?? "mac"
    var sans = [DER.context(2, Array("localhost".utf8)), DER.context(2, Array("\(host).local".utf8))]
    for ip in Set(["127.0.0.1", lanAddress]).sorted() {
      if let bytes = ipv4Bytes(ip) { sans.append(DER.context(7, bytes)) }
    }
    let now = Date()
    let der = try DER.selfSignedCertificate(
      key: privateKey, commonName: "Relate Health Graph (local)",
      notBefore: now.addingTimeInterval(-3600), notAfter: now.addingTimeInterval(825 * 86400),
      subjectAltNames: sans)
    let pem = PEMDocument(type: "CERTIFICATE", derBytes: der).pemString
    return (pem + "\n", privateKey.pem + "\n")
  }

  /// 256 random bits, base64url without padding (Python's `secrets.token_urlsafe(32)`).
  static func newToken() -> String {
    var bytes = [UInt8](repeating: 0, count: 32)
    precondition(SecRandomCopyBytes(kSecRandomDefault, bytes.count, &bytes) == errSecSuccess)
    return Data(bytes).base64EncodedString()
      .replacingOccurrences(of: "+", with: "-").replacingOccurrences(of: "/", with: "_")
      .replacingOccurrences(of: "=", with: "")
  }

  static func ipv4Bytes(_ ip: String) -> [UInt8]? {
    let parts = ip.split(separator: ".").compactMap { UInt8($0) }
    return parts.count == 4 ? parts : nil
  }
}
