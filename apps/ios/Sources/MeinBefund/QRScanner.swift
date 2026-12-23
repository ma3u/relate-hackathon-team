/*
 * Copyright (c) 2026 Sopra Steria SE and others
 *
 * This program and the accompanying materials are made available under the
 * terms of the Apache License, Version 2.0 which is available at
 * https://www.apache.org/licenses/LICENSE-2.0.
 *
 * SPDX-License-Identifier: Apache-2.0
 */

import SwiftUI
import UIKit
import VisionKit

/// VisionKit's live scanner, for QR codes only.
///
/// VisionKit is already what reads the lab sheets, so this adds no framework
/// and no permission: the camera prompt is the one the document scanner uses.
struct QRScanner: UIViewControllerRepresentable {
  /// Which Klarbefund link this scan is for: the EHDS hub's, or a local Relate receiver's.
  var prefix = "klarbefund://connect"
  let onCode: (String) -> Void
  let onCancel: () -> Void

  /// False in the simulator and on devices without the Neural Engine.
  static var isAvailable: Bool {
    DataScannerViewController.isSupported && DataScannerViewController.isAvailable
  }

  func makeUIViewController(context: Context) -> UINavigationController {
    let scanner = DataScannerViewController(
      recognizedDataTypes: [.barcode(symbologies: [.qr])],
      qualityLevel: .balanced, isHighlightingEnabled: true)
    scanner.delegate = context.coordinator
    scanner.navigationItem.leftBarButtonItem = UIBarButtonItem(
      systemItem: .cancel, primaryAction: UIAction { _ in onCancel() })
    try? scanner.startScanning()
    return UINavigationController(rootViewController: scanner)
  }

  func updateUIViewController(_ controller: UINavigationController, context: Context) {}

  func makeCoordinator() -> Coordinator { Coordinator(prefix: prefix, onCode: onCode) }

  final class Coordinator: NSObject, DataScannerViewControllerDelegate {
    let prefix: String
    let onCode: (String) -> Void
    private var done = false
    init(prefix: String, onCode: @escaping (String) -> Void) {
      self.prefix = prefix
      self.onCode = onCode
    }

    func dataScanner(
      _ dataScanner: DataScannerViewController, didAdd addedItems: [RecognizedItem],
      allItems: [RecognizedItem]
    ) {
      // The first Klarbefund link wins; any other QR code is ignored, so a
      // poster in the background cannot hijack the scan.
      for item in addedItems {
        if case let .barcode(code) = item, let text = code.payloadStringValue,
          text.hasPrefix(prefix), !done
        {
          done = true
          dataScanner.stopScanning()
          onCode(text)
          return
        }
      }
    }
  }
}
