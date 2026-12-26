/*
 * Copyright (c) 2026 Sopra Steria SE and others
 *
 * This program and the accompanying materials are made available under the
 * terms of the Apache License, Version 2.0 which is available at
 * https://www.apache.org/licenses/LICENSE-2.0.
 *
 * SPDX-License-Identifier: Apache-2.0
 */

import Foundation
import Testing

@testable import Shared

@Suite("Backup file: only the password opens it, and any change to it is refused")
struct BackupFileTests {
  private let password = "correct horse battery"
  private let id = UUID()

  private func scratch() -> URL {
    FileManager.default.temporaryDirectory.appendingPathComponent("\(UUID().uuidString).klarbackup")
  }

  private func made(_ entries: [(BackupFile.Item, Data)], finish: Bool = true) throws -> URL {
    let url = scratch()
    let writer = try BackupWriter(
      url: url, password: password,
      manifest: .init(created: Date(timeIntervalSince1970: 1_800_000_000), reports: 1))
    for (item, data) in entries { try writer.add(item, data) }
    if finish { try writer.finish() }
    return url
  }

  private func sample() -> [(BackupFile.Item, Data)] {
    [
      (.scan(id), Data(repeating: 7, count: 300_000)), (.report(id), Data("LDL 3.1".utf8)),
      (.profile, Data()), (.consents, Data("{}".utf8)),
    ]
  }

  @Test("a file with answers and analyses names version 2, any other stays readable for older apps")
  func versionFollowsTheContent() throws {
    for entries in [false, true] {
      let url = scratch()
      let writer = try BackupWriter(
        url: url, password: password, manifest: .init(created: Date(), reports: 0), entries: entries)
      if entries { try writer.add(.entries, Data("[]".utf8)) }
      try writer.finish()
      let raw = try Data(contentsOf: url)
      let length = Int(BackupFile.number(raw.dropFirst(BackupFile.magic.count).prefix(4)) as UInt32)
      let header = try JSONDecoder().decode(
        BackupFile.Header.self, from: raw.dropFirst(BackupFile.magic.count + 4).prefix(length))
      #expect(header.version == (entries ? 2 : 1))
      #expect(try read(url).map(\.0) == (entries ? [.entries] : []))
    }
  }

  private func read(_ url: URL, _ password: String? = nil) throws -> [(BackupFile.Item, Data)] {
    var found: [(BackupFile.Item, Data)] = []
    try BackupReader(url: url, password: password ?? self.password).forEach { found.append(($0, $1)) }
    return found
  }

  @Test("everything comes back, in order, and nothing of it is readable in the file")
  func roundTrip() throws {
    let url = try made(sample())
    let back = try read(url)
    #expect(back.map(\.0) == sample().map(\.0))
    #expect(back.map(\.1) == sample().map(\.1))
    #expect(try BackupReader(url: url, password: password).manifest.reports == 1)
    let raw = try Data(contentsOf: url)
    for secret in ["LDL", id.uuidString, "report/", "profile", "reports"] {
      #expect(raw.range(of: Data(secret.utf8)) == nil, "\(secret)")
    }
  }

  @Test("the wrong password opens nothing; the same one typed in another Unicode form does")
  func passwords() throws {
    let url = try made(sample())
    #expect(throws: BackupFile.Problem.wrongPassword) { try read(url, "correct horse batterY") }
    #expect(BackupFile.normalized("Stra\u{DF}e \u{FC}ber") == BackupFile.normalized("Stra\u{DF}e u\u{308}ber"))
    #expect(throws: BackupFile.Problem.passwordTooShort) {
      try BackupWriter(
        url: scratch(), password: "elevenchars", manifest: .init(created: Date(), reports: 0))
    }
  }

  @Test("the key derivation gives the published value (RFC 7914, section 11)")
  func derivation() throws {
    let key = try BackupFile.key(password: "Password", salt: Data("NaCl".utf8), rounds: 80_000)
    let hex = key.withUnsafeBytes { $0.map { String(format: "%02x", $0) }.joined() }
    #expect(hex == "4ddcd8f60b98be21830cee5ef22701f9641a4418d04c0414aeff08876b34ab56")
  }

  @Test("two files of the same data and password share no key")
  func salted() throws {
    #expect(try Data(contentsOf: made(sample())) != Data(contentsOf: made(sample())))
  }

  @Test("a file cut short, extended, changed anywhere or with entries swapped is refused")
  func tampering() throws {
    let small: [(BackupFile.Item, Data)] = [
      (.report(id), Data("a".utf8)), (.profile, Data("b".utf8)),
    ]
    let good = try Data(contentsOf: made(small))
    func refused(_ data: Data, _ what: String) throws {
      let url = scratch()
      try data.write(to: url)
      #expect(throws: BackupFile.Problem.self, "\(what)") { try read(url) }
    }
    #expect(throws: BackupFile.Problem.damaged) { try read(made(small, finish: false)) }
    try refused(good.dropLast(1), "one byte short")
    try refused(good + Data([0]), "one byte more")

    // The entries' boundaries, to change each part and to move whole entries.
    let headerLength = Int(BackupFile.number(good.dropFirst(BackupFile.magic.count).prefix(4)) as UInt32)
    var entries: [Data] = []
    var at = BackupFile.magic.count + 4 + headerLength
    let head = good.prefix(at)
    while at < good.count {
      let length = Int(BackupFile.number(good[(at + 1)..<(at + 9)]) as UInt64)
      entries.append(good[at..<(at + 9 + length)])
      at += 9 + length
    }
    #expect(entries.count == 4)
    try refused(head + entries[0] + entries[2] + entries[1] + entries[3], "swapped")
    try refused(head + entries[0] + entries[1] + entries[3], "one missing")
    try refused(head + entries[0] + entries[1] + entries[1] + entries[2] + entries[3], "repeated")
    try refused(head + entries[0] + entries[1] + entries[2], "no end")
    var offset = head.count
    for entry in entries {
      for position in [offset, offset + 9, offset + entry.count - 1] {
        var changed = good
        changed[position] ^= 1
        try refused(changed, "byte \(position)")
      }
      offset += entry.count
    }
  }

  @Test("a header cannot weaken the key or hang the app, and a newer version says so")
  func headers() throws {
    func file(_ header: BackupFile.Header) throws -> URL {
      let json = try JSONEncoder().encode(header)
      let url = scratch()
      try (BackupFile.magic + BackupFile.bytes(UInt32(json.count)) + json).write(to: url)
      return url
    }
    let salt = Data(repeating: 1, count: 32)
    for rounds in [1, 599_999, 2_000_000_000] {
      #expect(throws: BackupFile.Problem.damaged) {
        try read(file(.init(version: 1, kdf: "PBKDF2-HMAC-SHA256", rounds: rounds, salt: salt)))
      }
    }
    #expect(throws: BackupFile.Problem.newerVersion) {
      try read(file(.init(version: 3, kdf: "x", rounds: 1, salt: salt)))
    }
    let other = scratch()
    try Data("%PDF-1.7 something else entirely".utf8).write(to: other)
    #expect(throws: BackupFile.Problem.notABackup) { try read(other) }
  }

  @Test("an entry can only name a file of the store")
  func names() {
    for item in sample().map(\.0) + [.diagnostics(id)] {
      #expect(BackupFile.Item(name: item.name) == item)
    }
    for bad in ["", "report/", "report/../profile", "../\(id)", "scan/\(id)/x", "other/\(id)"] {
      #expect(BackupFile.Item(name: bad) == nil, "\(bad)")
    }
  }

  @Test("a suggested password is long, readable on paper and new each time")
  func suggestion() {
    let one = BackupFile.suggestedPassword()
    #expect(one.count == 29)
    #expect(one != BackupFile.suggestedPassword())
    #expect(!one.contains { "0o1il".contains($0) })
  }
}
