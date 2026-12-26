/*
 * Copyright (c) 2026 Sopra Steria SE and others
 *
 * This program and the accompanying materials are made available under the
 * terms of the Apache License, Version 2.0 which is available at
 * https://www.apache.org/licenses/LICENSE-2.0.
 *
 * SPDX-License-Identifier: Apache-2.0
 */

import CommonCrypto
import CryptoKit
import Foundation

/// The encrypted backup file: everything needed to bring the reports back on another iPhone, readable
/// only with the password the person chose.
///
/// The app never uploads it. App Review Guideline 5.1.3(ii) forbids an app to store personal health
/// information in iCloud, so the person saves the file where they want it.
///
/// Layout, all numbers big-endian:
///
///     "KLARBEFUND BACKUP\n" | UInt32 header length | header (JSON) | entries
///     entry = UInt8 last? | UInt64 length | AES-256-GCM(nonce, ciphertext, tag)
///
/// - The key is PBKDF2-HMAC-SHA256 of the password with a random salt of the file, both in Apple's own
///   CommonCrypto, so each file has a key of its own.
/// - Each entry is sealed on its own, so a file with hundreds of scanned pages is never in memory whole.
/// - Each entry authenticates the header, its position and whether it is the last. A changed header, a
///   swapped, repeated or missing entry and a file cut short are all refused.
public enum BackupFile {
  static let magic = Data("KLARBEFUND BACKUP\n".utf8)
  /// 2 when the file holds answers and assessments, which an app that knows only version 1 cannot
  /// read: it then says that the file is newer instead of calling it damaged. 1 otherwise.
  static let version = 2
  /// OWASP's figure for PBKDF2-HMAC-SHA256.
  static let rounds = 600_000
  /// What a file may ask for: fewer would be a weakened file, many more would hang the app.
  static let acceptedRounds = 600_000...5_000_000
  static let maxEntry = 1 << 30
  public static let fileExtension = "klarbackup"
  public static let minimumPassword = 12

  public enum Problem: Error, Equatable {
    case notABackup
    case newerVersion
    /// AES-GCM cannot tell a wrong password from a changed first entry.
    case wrongPassword
    case damaged
    case passwordTooShort
  }

  struct Header: Codable, Equatable {
    let version: Int
    let kdf: String
    let rounds: Int
    let salt: Data
  }

  /// What the file says about itself, sealed like the rest.
  public struct Manifest: Codable, Equatable, Sendable {
    public let created: Date
    public let reports: Int
    public init(created: Date, reports: Int) {
      self.created = created
      self.reports = reports
    }
  }

  // MARK: - Password

  /// The same password typed on another keyboard has to give the same key.
  static func normalized(_ password: String) -> Data {
    Data(password.precomposedStringWithCanonicalMapping.utf8)
  }

  public static func isLongEnough(_ password: String) -> Bool { password.count >= minimumPassword }

  /// Five groups of five, about 124 bits, without characters that look alike on paper.
  public static func suggestedPassword() -> String {
    let letters = Array("abcdefghjkmnpqrstuvwxyz23456789")
    return (0..<5).map { _ in String((0..<5).map { _ in letters.randomElement()! }) }
      .joined(separator: "-")
  }

  static func key(password: String, salt: Data, rounds: Int) throws -> SymmetricKey {
    let secret = normalized(password)
    var derived = [UInt8](repeating: 0, count: 32)
    let status = secret.withUnsafeBytes { p in
      salt.withUnsafeBytes { s in
        CCKeyDerivationPBKDF(
          CCPBKDFAlgorithm(kCCPBKDF2), p.bindMemory(to: CChar.self).baseAddress, secret.count,
          s.bindMemory(to: UInt8.self).baseAddress, salt.count,
          CCPseudoRandomAlgorithm(kCCPRFHmacAlgSHA256), UInt32(rounds), &derived, derived.count)
      }
    }
    guard status == kCCSuccess else { throw Problem.damaged }
    defer { derived.withUnsafeMutableBytes { _ = memset_s($0.baseAddress, $0.count, 0, $0.count) } }
    return SymmetricKey(data: derived)
  }

  static func associated(header: Data, index: UInt64, last: Bool) -> Data {
    Data(SHA256.hash(data: header)) + bytes(index) + Data([last ? 1 : 0])
  }

  static func bytes<T: FixedWidthInteger>(_ value: T) -> Data {
    withUnsafeBytes(of: value.bigEndian) { Data($0) }
  }

  static func number<T: FixedWidthInteger>(_ data: Data) -> T {
    data.reduce(0) { ($0 << 8) | T($1) }
  }

  // MARK: - Names

  /// What an entry may be called: the store's own files, and nothing that could leave its folder.
  public enum Item: Equatable, Sendable {
    case report(UUID)
    case scan(UUID)
    case diagnostics(UUID)
    case profile
    case consents
    /// The answers to the anamnesis and the assessments.
    case entries

    public init?(name: String) {
      switch name {
      case "profile": self = .profile
      case "consents": self = .consents
      case "entries": self = .entries
      default:
        let parts = name.split(separator: "/", omittingEmptySubsequences: false)
        guard parts.count == 2, let id = UUID(uuidString: String(parts[1])) else { return nil }
        switch parts[0] {
        case "report": self = .report(id)
        case "scan": self = .scan(id)
        case "diagnostics": self = .diagnostics(id)
        default: return nil
        }
      }
    }

    public var name: String {
      switch self {
      case .report(let id): return "report/\(id.uuidString)"
      case .scan(let id): return "scan/\(id.uuidString)"
      case .diagnostics(let id): return "diagnostics/\(id.uuidString)"
      case .profile: return "profile"
      case .consents: return "consents"
      case .entries: return "entries"
      }
    }
  }
}

/// Writes one backup file, entry by entry.
public final class BackupWriter {
  private let handle: FileHandle
  private let key: SymmetricKey
  private let header: Data
  private var index: UInt64 = 0

  /// `entries`: whether `Item.entries` will be written, which decides the version the file names.
  public init(url: URL, password: String, manifest: BackupFile.Manifest, entries: Bool = false) throws {
    guard BackupFile.isLongEnough(password) else { throw BackupFile.Problem.passwordTooShort }
    let salt = SymmetricKey(size: .bits256).withUnsafeBytes { Data($0) }
    header = try JSONEncoder().encode(
      BackupFile.Header(
        version: entries ? BackupFile.version : 1, kdf: "PBKDF2-HMAC-SHA256", rounds: BackupFile.rounds, salt: salt))
    key = try BackupFile.key(password: password, salt: salt, rounds: BackupFile.rounds)
    try (BackupFile.magic + BackupFile.bytes(UInt32(header.count)) + header).write(to: url)
    handle = try FileHandle(forWritingTo: url)
    try handle.seekToEnd()
    try write(JSONEncoder().encode(manifest), last: false)
  }

  public func add(_ item: BackupFile.Item, _ data: Data) throws {
    let name = Data(item.name.utf8)
    try write(BackupFile.bytes(UInt16(name.count)) + name + data, last: false)
  }

  /// Without this the file counts as cut short.
  public func finish() throws {
    try write(Data(), last: true)
    try handle.synchronize()
    try handle.close()
  }

  private func write(_ plain: Data, last: Bool) throws {
    let sealed = try AES.GCM.seal(
      plain, using: key,
      authenticating: BackupFile.associated(header: header, index: index, last: last)
    ).combined!
    try handle.write(
      contentsOf: Data([last ? 1 : 0]) + BackupFile.bytes(UInt64(sealed.count)) + sealed)
    index += 1
  }
}

/// Reads one. The key is derived once, so checking a file and then restoring it asks once.
public final class BackupReader {
  private let url: URL
  private let key: SymmetricKey
  private let header: Data
  private let start: UInt64
  public let manifest: BackupFile.Manifest

  public init(url: URL, password: String) throws {
    self.url = url
    let handle = try FileHandle(forReadingFrom: url)
    defer { try? handle.close() }
    guard try handle.read(upToCount: BackupFile.magic.count) == BackupFile.magic,
      let size = try handle.read(upToCount: 4), size.count == 4
    else { throw BackupFile.Problem.notABackup }
    let length: UInt32 = BackupFile.number(size)
    guard length > 0, length < 4096, let raw = try handle.read(upToCount: Int(length)),
      raw.count == Int(length)
    else { throw BackupFile.Problem.notABackup }
    struct Version: Decodable { let version: Int }
    guard let version = try? JSONDecoder().decode(Version.self, from: raw).version else {
      throw BackupFile.Problem.notABackup
    }
    guard version <= BackupFile.version else { throw BackupFile.Problem.newerVersion }
    guard let parsed = try? JSONDecoder().decode(BackupFile.Header.self, from: raw),
      parsed.kdf == "PBKDF2-HMAC-SHA256", BackupFile.acceptedRounds.contains(parsed.rounds),
      parsed.salt.count == 32
    else { throw BackupFile.Problem.damaged }
    header = raw
    key = try BackupFile.key(password: password, salt: parsed.salt, rounds: parsed.rounds)
    start = try handle.offset()
    guard let first = try Self.next(handle, key: key, header: raw, index: 0, whenRefused: .wrongPassword),
      !first.last, let manifest = try? JSONDecoder().decode(BackupFile.Manifest.self, from: first.plain)
    else { throw BackupFile.Problem.damaged }
    self.manifest = manifest
  }

  /// Every entry in order. Throws `damaged` at the first that is not what was written, and when the
  /// file ends early, so call it once to check before a second time to act.
  public func forEach(_ body: (BackupFile.Item, Data) throws -> Void) throws {
    let handle = try FileHandle(forReadingFrom: url)
    defer { try? handle.close() }
    try handle.seek(toOffset: start)
    var index: UInt64 = 0
    while true {
      let finished = try autoreleasepool { () throws -> Bool in
        guard
          let entry = try Self.next(
            handle, key: key, header: header, index: index, whenRefused: .damaged)
        else { throw BackupFile.Problem.damaged }
        defer { index += 1 }
        if entry.last {
          guard try handle.read(upToCount: 1)?.isEmpty ?? true else { throw BackupFile.Problem.damaged }
          return true
        }
        if index == 0 { return false }  // the manifest
        guard entry.plain.count >= 2 else { throw BackupFile.Problem.damaged }
        let length = Int(BackupFile.number(entry.plain.prefix(2)) as UInt16)
        let rest = entry.plain.dropFirst(2)
        guard rest.count >= length,
          let item = BackupFile.Item(name: String(decoding: rest.prefix(length), as: UTF8.self))
        else { throw BackupFile.Problem.damaged }
        try body(item, Data(rest.dropFirst(length)))
        return false
      }
      if finished { return }
    }
  }

  private static func next(
    _ handle: FileHandle, key: SymmetricKey, header: Data, index: UInt64,
    whenRefused refused: BackupFile.Problem
  ) throws -> (plain: Data, last: Bool)? {
    guard let head = try handle.read(upToCount: 9), head.count == 9 else { return nil }
    let last = head[head.startIndex] == 1
    let length: UInt64 = BackupFile.number(head.dropFirst())
    guard length >= 28, length <= UInt64(BackupFile.maxEntry),
      let sealed = try handle.read(upToCount: Int(length)), sealed.count == Int(length)
    else { return nil }
    do {
      return (
        try AES.GCM.open(
          AES.GCM.SealedBox(combined: sealed), using: key,
          authenticating: BackupFile.associated(header: header, index: index, last: last)), last
      )
    } catch { throw refused }
  }
}
