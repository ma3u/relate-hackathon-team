import CryptoKit
import Foundation

/// The private key of the receiver's certificate: P-384 since issue #75, or the P-256 key of a pairing
/// made before. An old pairing keeps working until the user makes a new code, because a new certificate
/// has a new fingerprint and every paired phone would have to scan again.
enum ReceiverKey {
  case p256(P256.Signing.PrivateKey)
  case p384(P384.Signing.PrivateKey)

  init?(pem: String) {
    if let key = try? P384.Signing.PrivateKey(pemRepresentation: pem) {
      self = .p384(key)
    } else if let key = try? P256.Signing.PrivateKey(pemRepresentation: pem) {
      self = .p256(key)
    } else {
      return nil
    }
  }

  var isP384: Bool { if case .p384 = self { true } else { false } }
  var bits: Int { isP384 ? 384 : 256 }

  var pem: String {
    switch self {
    case .p256(let key): key.pemRepresentation
    case .p384(let key): key.pemRepresentation
    }
  }

  /// 04 | X | Y | K, which `SecKeyCreateWithData` takes.
  var x963: Data {
    switch self {
    case .p256(let key): key.x963Representation
    case .p384(let key): key.x963Representation
    }
  }

  /// 04 | X | Y.
  var publicX963: Data {
    switch self {
    case .p256(let key): key.publicKey.x963Representation
    case .p384(let key): key.publicKey.x963Representation
    }
  }

  /// SubjectPublicKeyInfo with the named curve.
  var publicDER: [UInt8] {
    switch self {
    case .p256(let key): Array(key.publicKey.derRepresentation)
    case .p384(let key): Array(key.publicKey.derRepresentation)
    }
  }

  /// ecdsa-with-SHA256 for P-256, ecdsa-with-SHA384 for P-384: the hash `signature(for:)` uses.
  var signatureAlgorithm: [UInt8] {
    DER.sequence(DER.oid([0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x04, 0x03, isP384 ? 0x03 : 0x02]))
  }

  func signature(for data: [UInt8]) throws -> [UInt8] {
    switch self {
    case .p256(let key): Array(try key.signature(for: Data(data)).derRepresentation)
    case .p384(let key): Array(try key.signature(for: Data(data)).derRepresentation)
    }
  }

  /// RFC 5915 ECPrivateKey: version, d, the curve, the public point. The login keychain takes only this.
  var sec1: Data {
    let secret: [UInt8]
    let curve: [UInt8]
    switch self {
    case .p256(let key):
      secret = Array(key.rawRepresentation)
      curve = DER.oid([0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x03, 0x01, 0x07])  // prime256v1
    case .p384(let key):
      secret = Array(key.rawRepresentation)
      curve = DER.oid([0x2B, 0x81, 0x04, 0x00, 0x22])  // secp384r1
    }
    return Data(DER.sequence(
      DER.integer([1]), DER.octets(secret), DER.explicit(0, curve), DER.explicit(1, DER.bits(Array(publicX963)))))
  }
}
