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

/// A page is read whole and in two halves, and one of the two is kept.
///
/// Which reading finds more is the recogniser's doing and differs between
/// system versions; `SamplePracticeSheetTests` asserts what comes out. Here
/// is the choice itself, which is ours and the same on every system.
@Suite("A page read whole and in halves: which reading is kept")
struct PageInHalvesTests {

  static func reading(_ lines: String...) -> ExtractionResult {
    LabLineParser.extract(lines.joined(separator: "\n"), source: .ocrTranscribed)
  }

  static let haemoglobin = "Hämoglobin  14,8 g/dl  13,5 - 17,2"
  static let creatinine = "Kreatinin  0,92 mg/dl  0,70 - 1,20"
  static let glucose = "Glukose  94 mg/dl  70 - 99"

  @Test("the lines used here are read as results")
  func theLinesAreResults() {
    #expect(Self.reading(Self.haemoglobin, Self.creatinine, Self.glucose).coded.count == 3)
  }

  @Test("the halves are kept when they code a result the whole page has not")
  func halvesFindMore() {
    let whole = Self.reading(Self.creatinine, Self.glucose)
    let halves = Self.reading(Self.haemoglobin, Self.creatinine, Self.glucose)
    #expect(VisionDocumentReader.readsMore(halves, than: whole))
    #expect(!VisionDocumentReader.readsMore(whole, than: halves))
  }

  @Test("with as many values in both, the page's own reading stays")
  func asManyIsNotMore() {
    let whole = Self.reading(Self.creatinine, Self.glucose)
    #expect(!VisionDocumentReader.readsMore(whole, than: whole))
    #expect(!VisionDocumentReader.readsMore(Self.reading(Self.haemoglobin, Self.glucose), than: whole))
  }

  @Test(
    "a test with another result in the halves: they are not kept, whatever else they found",
    arguments: ["Kreatinin  0,97 mg/dl  0,70 - 1,20", "Kreatinin  < 0,92 mg/dl  0,70 - 1,20"])
  func contradiction(other: String) {
    let whole = Self.reading(Self.creatinine)
    let halves = Self.reading(Self.haemoglobin, other, Self.glucose)
    #expect(halves.coded.count == 3)
    #expect(!VisionDocumentReader.readsMore(halves, than: whole))
  }

  @Test("a value more is not worth a row that is in no list")
  func noRowVanishes() {
    let values = LabLineParser.extract(
      [Self.haemoglobin, Self.creatinine].joined(separator: "\n"), source: .ocrTranscribed)
    let one = Self.reading(Self.creatinine)
    func whole(reporting lines: [String]) -> ExtractionResult {
      ExtractionResult(
        coded: one.coded, unmapped: [], suspiciousLines: lines, source: .ocrTranscribed)
    }
    #expect(VisionDocumentReader.readsMore(values, than: whole(reporting: ["Hämoglobin [g/dl]"])))
    #expect(
      !VisionDocumentReader.readsMore(
        values, than: whole(reporting: ["Hämoglobin [g/dl]", "TSH [mU/l]"])))
  }

  @Test("nothing read in the whole page: the halves are kept")
  func nothingInTheWhole() {
    #expect(VisionDocumentReader.readsMore(Self.reading(Self.glucose), than: Self.reading("")))
  }
}
