import Foundation

/// Whether the Wi-Fi connection from the phone is safe against a future quantum computer (issue #75).
///
/// The receiver serves TLS from Apple's Network framework. From macOS 26 Apple offers and accepts the
/// hybrid key exchange X25519MLKEM768 by default, so a recording of the traffic stays unreadable even
/// once a quantum computer can break X25519. On macOS 14 and 15 the key exchange is X25519 alone.
/// Apple has no API that names the negotiated group, so this follows the system version; the tests in
/// `QuantumSafeTests` check it with an OpenSSL client that offers only X25519MLKEM768.
public enum TransportSecurity {
  public static let keyExchange = "X25519MLKEM768"

  public static var receiverIsQuantumSafe: Bool {
    ProcessInfo.processInfo.isOperatingSystemAtLeast(
      OperatingSystemVersion(majorVersion: 26, minorVersion: 0, patchVersion: 0))
  }
}
