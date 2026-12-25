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

/// The synthetic practice sheet as Apple's recogniser read it on macOS 26 (the
/// CI runner) and in the iOS 26.5 simulator, written down on 2026-12-22 by
/// `RecogniserRecordingTests` and replayed here without Vision.
///
/// At 100 dpi the lines of a note reach the result column, the gutter between
/// the two was not found, and four rows (five on iOS) were coded with the
/// limit of their range: triglycerides 150, printed 142.
@Suite("Recorded readings: a limit is never the result")
struct RecordedReadingTests {

  struct Recording: Decodable, CustomTestStringConvertible {
    let system: String
    let page: String
    let imageWidth: Int
    let imageHeight: Int
    let cells: [DocumentReconciler.Cell]
    let fragments: [DocumentReconciler.TextFragment]
    var testDescription: String { "\(system), \(page)" }

    /// What is coded from this reading, with some pieces lost on the way.
    func extraction(
      keeping kept: (DocumentReconciler.TextFragment) -> Bool = { _ in true }
    ) -> ExtractionResult {
      let fragments = fragments.filter(kept)
      let reconciled = DocumentReconciler.reconcile(cells: cells, fragments: fragments)
      return PageExtraction.extract(
        rows: reconciled.rows, orphans: reconciled.orphanedFragments, fragments: fragments,
        plainText: VisionDocumentReader.readingOrder(fragments),
        aspect: PageExtraction.aspect(width: imageWidth, height: imageHeight), cells: cells,
        source: .ocrTranscribed)
    }
  }

  static let recordings: [Recording] = {
    do {
      return try JSONDecoder().decode(
        [Recording].self, from: SamplePracticeSheetTests.fixture("practice-sheet-readings.json"))
    } catch {
      fatalError("practice-sheet-readings.json: \(error)")
    }
  }()

  /// Rows coded of 22. What is missing was not read, or was read as something
  /// else, and is reported. A better parser may raise a number here.
  static let coded: [String: Int] = [
    "macOS 26, 100dpi": 19, "macOS 26, 150dpi": 20, "macOS 26, 200dpi": 21,
    "macOS 26, 300dpi": 19, "macOS 26, scan-200dpi": 20, "macOS 26, scan-300dpi": 20,
    "iOS 26.5 Simulator, 100dpi": 18, "iOS 26.5 Simulator, 150dpi": 21,
    "iOS 26.5 Simulator, 200dpi": 20, "iOS 26.5 Simulator, 300dpi": 21,
    "iOS 26.5 Simulator, scan-200dpi": 20, "iOS 26.5 Simulator, scan-300dpi": 21,
  ]

  @Test("every recording: no value the sheet does not print", arguments: recordings)
  func replayed(_ recording: Recording) {
    let extraction = recording.extraction()
    SamplePracticeSheetTests.expectNoWrongValue(extraction)
    SamplePracticeSheetTests.expectNoWrongLimit(extraction)
    #expect(extraction.coded.count == Self.coded[recording.testDescription])
    // A row that is not coded is in front of the person, one way or the other.
    #expect(
      extraction.coded.count + extraction.unmapped.count + extraction.suspiciousLines.count >= 22)
  }

  /// A recogniser loses pieces, never the same ones. Whatever is lost, names,
  /// headings, half the page or nearly every result, what is left must not
  /// turn a limit into a result.
  @Test("pieces lost at random: still no wrong value", arguments: recordings)
  func piecesLost(_ recording: Recording) {
    var state: UInt64 = 20_261_222
    func chance() -> Double {
      state = state &* 6_364_136_223_846_793_005 &+ 1_442_695_040_888_963_407
      return Double(state >> 33) / Double(1 << 31)
    }
    for round in 0..<10 {
      let extraction = recording.extraction { piece in
        let isHeading = piece.region.midY > 0.855
        let isResult = piece.region.x > 0.46 && !isHeading
        switch round % 5 {
        case 0: return chance() > 0.15
        case 1: return !isHeading && chance() > 0.3
        case 2: return !isResult || chance() > 0.8
        case 3: return !(isResult || isHeading) || chance() > 0.8
        default: return chance() > 0.5
        }
      }
      SamplePracticeSheetTests.expectNoWrongValue(extraction)
    }
  }

  // MARK: - The line grammar by itself

  static func read(_ lines: String...) -> ExtractionResult {
    LabLineParser.extract(lines.joined(separator: "\n"), source: .ocrTranscribed)
  }

  @Test(
    "a bound with a number behind it is reported, not read",
    arguments: [
      "Triglyceride [mg/dl]  < 150 mg/dl  142", "HDL-Cholesterin [mg/dl]  > 40 mg/dl  54",
      "HbA1c [%]  < 5.7%  5.4", "CRP [mg/l]  < 5.0 mg/l  1.2 +",
      "HbA1c 1%]  < 5.7 %  5.4",
    ])
  func boundThenNumber(line: String) {
    let result = Self.read(line)
    #expect(result.coded.isEmpty && result.unmapped.isEmpty)
    #expect(result.suspiciousLines == [line])
  }

  @Test("on a page that prints limits first, a limit whose result was lost is reported")
  func limitWithoutItsResult() {
    let page = Self.read(
      "Glukose [mg/dl]  70 - 99 mg/dl  94", "Kreatinin [mg/dl]  0.70 - 1.20 mg/dl",
      "CRP [mg/l]  < 5.0 mg/l", "Cholesterin [mg/dl]  200 mg/dl")
    #expect(page.coded.isEmpty)
    #expect(page.suspiciousLines.count == 4)
  }

  @Test("on an ordinary page a result below the detection limit is still a result")
  func belowDetection() {
    let page = Self.read(
      "Kreatinin  0,92  mg/dl  0,70 - 1,20", "Ferritin  <10  µg/l  30 - 400", "CRP  <0,6  mg/l  < 5,0",
      "LDL-Cholesterin  141  mg/dl  < 116", "Triglyceride  <50  mg/dl", "Basophile  1%  0 - 2")
    #expect(page.suspiciousLines.isEmpty)
    #expect((page.coded.map(\.raw) + page.unmapped.map(\.raw)).map(\.value).sorted() == [0.6, 0.92, 1, 10, 50, 141])
  }

  @Test("an unread line stays unread when the report is coded again without its page")
  func recoded() {
    let lines = ["CRP [mg/l]  < 5.0 mg/l", "Triglyceride [mg/dl]  < 150 mg/dl  142"]
    let stored = ExtractionResult(
      coded: [], unmapped: [], suspiciousLines: lines, source: .ocrTranscribed)
    let outcome = LabRecoder.recode(stored)
    #expect(outcome.extraction.coded.isEmpty)
    #expect(outcome.extraction.suspiciousLines == lines)
  }

  @Test("the unit's bracket read as a letter comes off the name, a word does not")
  func brokenBracket() {
    #expect(SheetLayout.brokenBracket("MCH/HBE Ipg]")?.label == "MCH/HBE")
    #expect(
      Analytes.normaliseUnit(SheetLayout.brokenBracket("MCV IfI]")?.inside ?? "")
        == Analytes.normaliseUnit("fl"))
    #expect(SheetLayout.brokenBracket("Hämatokrit 1%]")?.inside == "%")
    #expect(SheetLayout.brokenBracket("MCV H]")?.label == "MCV")
    #expect(SheetLayout.brokenBracket("T4 frei]") == nil)
    #expect(SheetLayout.brokenBracket("Albumin U]") == nil)
    #expect(SheetLayout.brokenBracket("MCV [fl]") == nil)
  }
}
