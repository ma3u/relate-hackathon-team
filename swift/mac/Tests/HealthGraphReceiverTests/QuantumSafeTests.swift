import Foundation
import Testing

@testable import HealthGraphReceiver
import HealthGraphReceiverNIOSSL

/// Issue #75: the receivers must negotiate the hybrid post-quantum key exchange X25519MLKEM768, so a
/// recording of the Wi-Fi traffic cannot be decrypted later by a quantum computer. Apple has no API that
/// names the negotiated group, so an OpenSSL client (3.5 or later) offers only that group: the handshake
/// succeeds only if the server speaks it.
enum PQProbe {
  static let group = "X25519MLKEM768"

  /// An OpenSSL that knows ML-KEM: $OPENSSL, then Homebrew's. macOS's own /usr/bin/openssl is LibreSSL.
  static let openssl: String? = {
    let candidates = [ProcessInfo.processInfo.environment["OPENSSL"], "/opt/homebrew/bin/openssl",
      "/usr/local/bin/openssl"].compactMap { $0 }
    return candidates.first { path in
      FileManager.default.isExecutableFile(atPath: path)
        && run(path, ["list", "-kem-algorithms"]).contains("ML-KEM-768")
    }
  }()

  /// Apple turns X25519MLKEM768 on in Network.framework from macOS 26.
  static let appleTLSHasMLKEM = ProcessInfo.processInfo.isOperatingSystemAtLeast(
    OperatingSystemVersion(majorVersion: 26, minorVersion: 0, patchVersion: 0))

  /// The group the server agreed to, or nil when the handshake failed.
  static func negotiatedGroup(port: Int) -> String? {
    guard let openssl else { return nil }
    let out = run(openssl, ["s_client", "-connect", "127.0.0.1:\(port)", "-tls1_3", "-groups", group,
      "-brief"], input: Data())
    return out.split(separator: "\n").lazy.compactMap { line -> String? in
      let parts = line.split(separator: ":", maxSplits: 1).map { $0.trimmingCharacters(in: .whitespaces) }
      guard parts.count == 2, parts[0] == "Negotiated TLS1.3 group" || parts[0] == "Peer Temp Key"
      else { return nil }
      return parts[1].split(separator: ",").first.map(String.init)
    }.first
  }

  static func run(_ path: String, _ args: [String], input: Data? = nil) -> String {
    let p = Process()
    p.executableURL = URL(fileURLWithPath: path)
    p.arguments = args
    let out = Pipe()
    p.standardOutput = out
    p.standardError = out
    if let input {
      let inPipe = Pipe()
      p.standardInput = inPipe
      inPipe.fileHandleForWriting.write(input)
      try? inPipe.fileHandleForWriting.close()
    }
    guard (try? p.run()) != nil else { return "" }
    let data = out.fileHandleForReading.readDataToEndOfFile()
    p.waitUntilExit()
    return String(decoding: data, as: UTF8.self)
  }
}

/// In the serialized "Receiver over HTTPS" suite: the app's receiver puts its identity in the keychain,
/// and two suites doing that at once make the keychain refuse one of them.
extension ReceiverTests {
  /// The Mac app's receiver (Apple TLS). From macOS 26 it must agree to X25519MLKEM768; before that it
  /// cannot, and the app says so (`TransportSecurity`).
  @Test(.enabled(if: PQProbe.openssl != nil, "needs OpenSSL 3.5+ (brew install openssl)"))
  func appReceiverNegotiatesMLKEM() throws {
    let s = try Running.start()
    defer { s.server.stop() }
    let group = PQProbe.negotiatedGroup(port: s.port)
    if PQProbe.appleTLSHasMLKEM {
      #expect(group == PQProbe.group)
    } else {
      #expect(group == nil)
    }
    #expect(TransportSecurity.receiverIsQuantumSafe == PQProbe.appleTLSHasMLKEM)
  }

  /// The command-line receiver (BoringSSL in swift-nio-ssl) on every macOS.
  @Test(.enabled(if: PQProbe.openssl != nil, "needs OpenSSL 3.5+ (brew install openssl)"))
  func commandLineReceiverNegotiatesMLKEM() throws {
    let dir = try tempDir()
    let identity = try Identity.ensure(in: dir.appendingPathComponent("config"), host: "127.0.0.1")
    let core = ReceiverCore(store: dir.appendingPathComponent("health.rl"), token: identity.token, name: "cli") { _ in }
    let server = try NIOSSLReceiverServer(core: core, identity: identity)
    defer { server.stop() }
    let port = try server.start(host: "127.0.0.1", port: 0)
    #expect(PQProbe.negotiatedGroup(port: port) == PQProbe.group)
  }
}
