import Foundation
import HealthGraphReceiver
import Security

/// The pairing identity (the receiver's certificate, its private key and the token the iPhone sends) in
/// the data protection keychain: this Mac only, readable while the user is logged in, never in a backup,
/// and never a plain file. Earlier versions kept the three as files in `pairing/`; `adopt` moves them over
/// once, so the paired iPhone keeps working.
struct PairingKeychain: IdentityStorage {
  private let service = "red.mabu.meinbefund.pairing"

  func read(_ name: String) throws -> Data? {
    find(name, dataProtection: true) ?? find(name, dataProtection: false)
  }

  func write(_ name: String, _ data: Data) throws {
    try remove(name)
    do {
      try add(name, data, dataProtection: true)
    } catch let error as NSError where error.code == Int(errSecMissingEntitlement) {
      // A build without the keychain entitlement (an unsigned development build).
      try add(name, data, dataProtection: false)
    }
  }

  func remove(_ name: String) throws {
    for dataProtection in [true, false] {
      let status = SecItemDelete(base(name, dataProtection: dataProtection) as CFDictionary)
      guard [errSecSuccess, errSecItemNotFound, errSecMissingEntitlement].contains(status) else {
        throw Self.failure(status)
      }
    }
  }

  /// Moves an identity an earlier version kept as files in `folder` into the keychain. A file goes only
  /// once the keychain reads back the same bytes; the folder goes when it is empty.
  func adopt(files folder: URL) throws {
    let files = FileIdentityStorage(folder)
    for name in Identity.names {
      guard let data = try files.read(name) else { continue }
      if try read(name) != data { try write(name, data) }
      if try read(name) == data { try files.remove(name) }
    }
    if (try? FileManager.default.contentsOfDirectory(atPath: folder.path))?.isEmpty == true {
      try? FileManager.default.removeItem(at: folder)
    }
  }

  private func base(_ name: String, dataProtection: Bool) -> [String: Any] {
    var query: [String: Any] = [
      kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: service,
      kSecAttrAccount as String: name,
    ]
    if dataProtection { query[kSecUseDataProtectionKeychain as String] = true }
    return query
  }

  private func find(_ name: String, dataProtection: Bool) -> Data? {
    var query = base(name, dataProtection: dataProtection)
    query[kSecReturnData as String] = true
    var item: CFTypeRef?
    guard SecItemCopyMatching(query as CFDictionary, &item) == errSecSuccess else { return nil }
    return item as? Data
  }

  private func add(_ name: String, _ data: Data, dataProtection: Bool) throws {
    var add = base(name, dataProtection: dataProtection)
    add[kSecValueData as String] = data
    add[kSecAttrAccessible as String] = kSecAttrAccessibleWhenUnlockedThisDeviceOnly
    add[kSecAttrLabel as String] = "Klarbefund pairing (\(name))"
    let status = SecItemAdd(add as CFDictionary, nil)
    guard status == errSecSuccess else { throw Self.failure(status) }
  }

  private static func failure(_ status: OSStatus) -> NSError {
    NSError(domain: NSOSStatusErrorDomain, code: Int(status),
            userInfo: [NSLocalizedDescriptionKey: "The keychain refused the pairing (\(status))."])
  }
}
