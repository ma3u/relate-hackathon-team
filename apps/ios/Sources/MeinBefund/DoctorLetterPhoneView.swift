/*
 * Copyright (c) 2026 Sopra Steria SE and others
 *
 * This program and the accompanying materials are made available under the
 * terms of the Apache License, Version 2.0 which is available at
 * https://www.apache.org/licenses/LICENSE-2.0.
 *
 * SPDX-License-Identifier: Apache-2.0
 */
#if RISK_OVERVIEW

import HealthGraph
import SwiftUI
import UIKit
import WebKit

/// The doctor's letter on the iPhone: for the GP or a specialist (one health risk), short or full, in
/// German or English, as the same A4 page the Mac prints (HealthGraph's `DoctorLetter`). Built on this
/// phone from its graph; nothing is loaded from anywhere, and it leaves only through the share sheet
/// or a printer.
struct DoctorLetterPhoneView: View {
  @ObservedObject var graph: OnDeviceGraph

  private struct Risk: Identifiable, Sendable {
    let id: String, name: String, values: Int
  }

  /// Nil for the GP, else the health risk the specialist looks at.
  @State private var risk: String?
  @State private var language = GraphScreen.language
  @State private var detail: DoctorLetter.Detail = .brief
  @State private var risks: [Risk] = []
  @State private var html: String?
  @State private var problem: String?
  @State private var page = LetterPage()
  @State private var sharing: SharedLetter?

  private struct SharedLetter: Identifiable {
    let id = UUID()
    let url: URL
  }

  private var reloadKey: String { "\(risk ?? "gp")|\(language.rawValue)|\(detail.rawValue)|\(graph.version)" }

  var body: some View {
    VStack(spacing: 0) {
      controls.padding(.horizontal).padding(.vertical, 8)
      Divider()
      if let problem {
        ContentUnavailableView("The letter could not be built", systemImage: "exclamationmark.triangle", description: Text(problem))
      } else if let html {
        LetterWebView(html: html, page: page).accessibilityIdentifier("letter-page")
      } else {
        ProgressView().frame(maxWidth: .infinity, maxHeight: .infinity)
      }
    }
    .navigationTitle("Doctor's letter")
    .navigationBarTitleDisplayMode(.inline)
    .toolbar {
      ToolbarItemGroup(placement: .primaryAction) {
        Button { printLetter() } label: { Label("Print", systemImage: "printer") }
          .accessibilityIdentifier("letter-print")
        Button { share() } label: { Label("Share as PDF", systemImage: "square.and.arrow.up") }
          .accessibilityIdentifier("letter-share")
      }
    }
    .disabled(html == nil && problem == nil)
    .task(id: reloadKey) { await load() }
    .sheet(item: $sharing) { letter in
      ShareSheet(items: [letter.url]) {
        sharing = nil
        LetterFile.removeLeftovers()
      }
    }
  }

  private var controls: some View {
    VStack(spacing: 8) {
      HStack {
        Menu {
          Picker("For", selection: $risk) {
            Text("GP").tag(String?.none)
            ForEach(risks) { r in
              Text("Specialist: \(DoctorLetter.riskName(r.id, r.name, language: GraphScreen.language))").tag(String?.some(r.id))
            }
          }
        } label: {
          HStack(spacing: 4) {
            Text(recipient).lineLimit(1)
            Image(systemName: "chevron.up.chevron.down").font(.caption)
          }
        }
        .accessibilityIdentifier("letter-recipient")
        Spacer()
      }
      HStack {
        Picker("Length", selection: $detail) {
          Text("Short").tag(DoctorLetter.Detail.brief)
          Text("Full").tag(DoctorLetter.Detail.full)
        }
        Picker("Language", selection: $language) {
          Text(verbatim: "Deutsch").tag(DoctorLetter.Language.de)
          Text(verbatim: "English").tag(DoctorLetter.Language.en)
        }
      }
      .pickerStyle(.segmented)
    }
  }

  private var recipient: String {
    guard let risk, let r = risks.first(where: { $0.id == risk }) else { return String(localized: "For: GP") }
    return String(localized: "Specialist: \(DoctorLetter.riskName(r.id, r.name, language: GraphScreen.language))")
  }

  private func load() async {
    let variant: DoctorLetter.Variant = risk.map { .specialist($0) } ?? .gp
    let language = language, detail = detail
    do {
      let (letter, found) = try await OnDeviceGraph.reading { store in
        (
          try store.doctorLetter(variant).html(language: language, detail: detail),
          try store.letterRisks().filter { $0.values > 0 }.map { Risk(id: $0.id, name: $0.name, values: $0.values) }
        )
      }
      guard !Task.isCancelled else { return }
      html = letter
      risks = found
      problem = nil
    } catch {
      guard !Task.isCancelled else { return }
      problem = String(describing: error)
    }
  }

  private var name: String {
    let base = language == .de ? "Arztbrief" : "Doctor's letter"
    let focus = risk ?? (language == .de ? "Hausarzt" : "GP")
    let day = ISO8601DateFormatter.string(from: Date(), timeZone: .current, formatOptions: [.withFullDate])
    return "\(base) \(focus) \(day)"
  }

  private func share() {
    guard let web = page.view else { return }
    do {
      sharing = SharedLetter(url: try LetterFile.write(LetterFile.pdf(web), name: name))
    } catch {
      problem = error.localizedDescription
    }
  }

  private func printLetter() {
    guard let web = page.view else { return }
    let info = UIPrintInfo(dictionary: nil)
    info.jobName = name
    info.outputType = .general
    let controller = UIPrintInteractionController.shared
    controller.printInfo = info
    controller.printPageRenderer = LetterRenderer.of(web)
    controller.present(animated: true)
  }
}

/// The web view that shows the letter, kept so sharing and printing can reach it.
@MainActor final class LetterPage {
  weak var view: WKWebView?
}

private struct LetterWebView: UIViewRepresentable {
  let html: String
  let page: LetterPage

  func makeCoordinator() -> Coordinator { Coordinator() }

  func makeUIView(context: Context) -> WKWebView {
    let config = WKWebViewConfiguration()
    config.websiteDataStore = .nonPersistent()  // nothing of the letter is kept on disk
    config.defaultWebpagePreferences.allowsContentJavaScript = false
    let web = WKWebView(frame: .zero, configuration: config)
    web.navigationDelegate = context.coordinator
    page.view = web
    return web
  }

  func updateUIView(_ web: WKWebView, context: Context) {
    page.view = web
    guard context.coordinator.shown != html else { return }
    context.coordinator.shown = html
    web.loadHTMLString(Self.phone(html), baseURL: nil)
  }

  /// A margin on the screen only: on paper the page has its own.
  static func phone(_ html: String) -> String {
    html.replacingOccurrences(
      of: "</head>", with: "<style>@media screen { body { padding: 0 16px 24px; } }</style></head>")
  }

  final class Coordinator: NSObject, WKNavigationDelegate {
    var shown: String?

    /// The letter never navigates away; an https link to a source opens in Safari.
    func webView(
      _ webView: WKWebView, decidePolicyFor action: WKNavigationAction,
      decisionHandler: @escaping @MainActor (WKNavigationActionPolicy) -> Void
    ) {
      if action.navigationType == .linkActivated {
        if let url = action.request.url, url.scheme == "https" { UIApplication.shared.open(url) }
        return decisionHandler(.cancel)
      }
      decisionHandler(action.request.url?.scheme == "about" ? .allow : .cancel)
    }
  }
}

/// The letter's pages: A4 with the margins the Mac prints.
private final class LetterRenderer: UIPrintPageRenderer {
  static let a4 = CGRect(x: 0, y: 0, width: 595.28, height: 841.89)

  @MainActor static func of(_ web: WKWebView) -> LetterRenderer {
    let renderer = LetterRenderer()
    renderer.addPrintFormatter(web.viewPrintFormatter(), startingAtPageAt: 0)
    return renderer
  }

  override var paperRect: CGRect { Self.a4 }
  override var printableRect: CGRect { Self.a4.insetBy(dx: 36, dy: 36) }
}

enum LetterFile {
  static var folder: URL { FileManager.default.temporaryDirectory.appendingPathComponent("export-letter", isDirectory: true) }

  @MainActor static func pdf(_ web: WKWebView) -> Data {
    let renderer = LetterRenderer.of(web)
    let data = NSMutableData()
    UIGraphicsBeginPDFContextToData(data, renderer.paperRect, nil)
    renderer.prepare(forDrawingPages: NSRange(location: 0, length: renderer.numberOfPages))
    for page in 0..<renderer.numberOfPages {
      UIGraphicsBeginPDFPage()
      renderer.drawPage(at: page, in: UIGraphicsGetPDFContextBounds())
    }
    UIGraphicsEndPDFContext()
    return data as Data
  }

  /// In the temporary folder until the share sheet closes; `DataExport.removeLeftovers` at launch
  /// takes what a killed app left behind.
  static func write(_ pdf: Data, name: String) throws -> URL {
    removeLeftovers()
    try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
    let url = folder.appendingPathComponent("\(name).pdf")
    try pdf.write(to: url, options: [.atomic, .completeFileProtection])
    return url
  }

  static func removeLeftovers() { try? FileManager.default.removeItem(at: folder) }
}

#endif  // RISK_OVERVIEW
