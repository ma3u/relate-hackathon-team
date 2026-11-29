import CryptoKit
import Foundation
import Security

/// The graph at rest: while Klarbefund for Mac is closed, `health.rl` exists only
/// as `health.rl.sealed`, AES-256-GCM with a key that never leaves this Mac's
/// keychain. Opening the app unseals it; quitting seals it again.
enum Seal {
  private static let service = "red.mabu.meinbefund.graph-key"
  private static let account = "health.rl"

  static func open(sealed: URL, into store: URL) throws {
    let fm = FileManager.default
    guard fm.fileExists(atPath: sealed.path) else { return }
    // A store newer than the seal means the app stopped without sealing: keep it.
    if fm.fileExists(atPath: store.path), modified(store) >= modified(sealed) {
      try fm.removeItem(at: sealed)
      return
    }
    let box = try AES.GCM.SealedBox(combined: Data(contentsOf: sealed))
    let plain = try AES.GCM.open(box, using: key())
    try write(plain, to: store)
    try fm.removeItem(at: sealed)
  }

  static func close(_ store: URL, into sealed: URL) throws {
    let fm = FileManager.default
    guard fm.fileExists(atPath: store.path) else { return }
    let box = try AES.GCM.seal(Data(contentsOf: store), using: key())
    guard let combined = box.combined else { throw CocoaError(.fileWriteUnknown) }
    try write(combined, to: sealed)
    try fm.removeItem(at: store)
  }

  private static func write(_ data: Data, to url: URL) throws {
    try data.write(to: url, options: [.atomic])
    try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path)
  }

  private static func modified(_ url: URL) -> Date {
    (try? FileManager.default.attributesOfItem(atPath: url.path)[.modificationDate] as? Date) ?? .distantPast
  }

  /// The 256-bit key, made once and kept in the data protection keychain: this Mac only, readable while
  /// the user is logged in, and not in a backup. The file-based login keychain would ignore "this device
  /// only" and travel in Time Machine next to `health.rl.sealed`; a key an earlier version put there is
  /// moved over once and removed from it.
  private static func key() throws -> SymmetricKey {
    if let data = find(dataProtection: true) { return SymmetricKey(data: data) }
    if let legacy = find(dataProtection: false) {
      // A build without the keychain entitlement (an unsigned development build) cannot use the data
      // protection keychain; it keeps the key where it is rather than lose the graph.
      // The old item goes only once the new one reads back the same: the key is the only way into
      // the sealed graph.
      if (try? add(legacy, dataProtection: true)) != nil, find(dataProtection: true) == legacy {
        SecItemDelete(base(dataProtection: false) as CFDictionary)
      }
      return SymmetricKey(data: legacy)
    }
    let key = SymmetricKey(size: .bits256)
    let data = key.withUnsafeBytes { Data($0) }
    do {
      try add(data, dataProtection: true)
    } catch let error as NSError where error.code == Int(errSecMissingEntitlement) {
      try add(data, dataProtection: false)
    }
    return key
  }

  private static func base(dataProtection: Bool) -> [String: Any] {
    var query: [String: Any] = [
      kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: service,
      kSecAttrAccount as String: account,
    ]
    if dataProtection { query[kSecUseDataProtectionKeychain as String] = true }
    return query
  }

  private static func find(dataProtection: Bool) -> Data? {
    var query = base(dataProtection: dataProtection)
    query[kSecReturnData as String] = true
    var item: CFTypeRef?
    guard SecItemCopyMatching(query as CFDictionary, &item) == errSecSuccess else { return nil }
    return item as? Data
  }

  private static func add(_ data: Data, dataProtection: Bool) throws {
    var add = base(dataProtection: dataProtection)
    add[kSecValueData as String] = data
    add[kSecAttrAccessible as String] = kSecAttrAccessibleWhenUnlockedThisDeviceOnly
    add[kSecAttrLabel as String] = "Klarbefund health graph key"
    let status = SecItemAdd(add as CFDictionary, nil)
    guard status == errSecSuccess else {
      throw NSError(domain: NSOSStatusErrorDomain, code: Int(status),
                    userInfo: [NSLocalizedDescriptionKey: "The keychain refused the graph key (\(status))."])
    }
  }
}
