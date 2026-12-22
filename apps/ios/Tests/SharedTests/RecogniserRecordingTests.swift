/*
 * Copyright (c) 2026 Sopra Steria SE and others
 *
 * This program and the accompanying materials are made available under the
 * terms of the Apache License, Version 2.0 which is available at
 * https://www.apache.org/licenses/LICENSE-2.0.
 *
 * SPDX-License-Identifier: Apache-2.0
 */

import CoreGraphics
import Foundation
import Testing

@testable import Shared

/// Writes down what the recogniser on this system returns for the synthetic
/// sheets, so a reading that only one macOS or iOS version gives can be
/// replayed on every other (`RecordedReadingTests`).
///
/// Runs only when `RECORD_READINGS` names a folder:
///
///     RECORD_READINGS=/tmp/readings swift test --filter RecogniserRecordingTests
///
/// Synthetic pages only (README, rule 1).
@Suite("Recording the recogniser", .serialized)
struct RecogniserRecordingTests {
  static let folder = ProcessInfo.processInfo.environment["RECORD_READINGS"]

  @Test("the synthetic sheets, as this system reads them", .enabled(if: folder != nil))
  func record() async throws {
    let folder = URL(fileURLWithPath: try #require(Self.folder))
    try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
    let sheet = try SamplePracticeSheetTests.fixture("three-column-practice-sheet.pdf")
    let scan = try SamplePracticeSheetTests.fixture("three-column-practice-sheet-scan.pdf")
    let clean = try ScanDocument.pdf(pages: [SyntheticSheet.render(.clean)])
    let pages: [(name: String, pdf: Data, dpi: CGFloat)] = [
      ("practice-sheet-100dpi", sheet, 100), ("practice-sheet-150dpi", sheet, 150),
      ("practice-sheet-200dpi", sheet, 200), ("practice-sheet-300dpi", sheet, 300),
      ("practice-sheet-scan-200dpi", scan, 200), ("practice-sheet-scan-300dpi", scan, 300),
      ("eight-rows-300dpi", clean, 300),
    ]
    let encoder = JSONEncoder()
    encoder.outputFormatting = [.sortedKeys]
    for page in pages {
      let image = try #require(ScanDocument.rasterise(page.pdf, page: 1, dpi: page.dpi))
      let reading = try await VisionDocumentReader.read(image, page: 1)
      let record = ScanDiagnostics.page(reading, page: 1, seconds: 0)
      try encoder.encode(record).write(to: folder.appendingPathComponent("\(page.name).json"))
    }
  }
}
