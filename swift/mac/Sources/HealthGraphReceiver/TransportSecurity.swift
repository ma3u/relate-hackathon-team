import Foundation

/// Whether the receiver's key exchange includes ML-KEM, the new NIST standard (issue #75).
///
/// On 2 December 2026 the NSA, CISA and ONCD warned of weaknesses in some classical cryptography in use
/// and asked for a fast move to the NIST post-quantum standards. The receiver serves TLS from Apple's
/// Network framework, which offers and accepts the hybrid X25519MLKEM768 by default from macOS 26: the
/// traffic stays unreadable as long as either half holds. On macOS 14 and 15 it is X25519 alone.
/// Apple has no API that names the negotiated group, so this follows the system version; `MLKEMTests`
/// check it with an OpenSSL client that offers only X25519MLKEM768.
public enum TransportSecurity {
  public static let keyExchange = "X25519MLKEM768"

  public static var receiverOffersMLKEM: Bool {
    ProcessInfo.processInfo.isOperatingSystemAtLeast(
      OperatingSystemVersion(majorVersion: 26, minorVersion: 0, patchVersion: 0))
  }
}
