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

/// The screens that work on the health graph of this phone, as on the Mac: the anamnesis, the
/// doctor's letter, and the analyses that came from the Mac.
///
/// Not in an App Store build (`RISK_OVERVIEW`, project.yml): they score questionnaires and relate
/// values to health risks, like the 3D view.
enum GraphScreen: String, Identifiable {
  case anamnesis, letter, analyses
  var id: String { rawValue }

  /// The language the app speaks, for the texts the HealthGraph library writes.
  static var language: DoctorLetter.Language {
    DoctorLetter.Language(locale: Locale(identifier: Bundle.main.preferredLocalizations.first ?? "en"))
  }

  static func day(_ iso: String) -> String { language == .de ? German.date(iso) : String(iso.prefix(10)) }
}

/// The rows at the top of the reports.
struct GraphShortcuts: View {
  @ObservedObject var model: AppModel

  var body: some View {
    ShortcutRow(
      title: "Anamnesis", detail: Text("Questions your values leave open, and protocols"),
      systemImage: "list.bullet.clipboard", id: "home-anamnesis"
    ) { model.graphScreen = .anamnesis }
    ShortcutRow(
      title: "Doctor's letter", detail: Text("Your values and answers on paper, for a visit"),
      systemImage: "doc.text", id: "home-letter"
    ) { model.graphScreen = .letter }
    if model.entries.contains(where: { $0.assessment != nil }) {
      ShortcutRow(
        title: "Analyses", detail: Text("What earlier readings of your values concluded"),
        systemImage: "text.magnifyingglass", id: "home-analyses"
      ) { model.graphScreen = .analyses }
    }
  }
}

extension AppModel {
  /// One round of the sync with the paired Mac: ours go there, the ones we lack come here.
  func syncAnalyses(with export: LocalRelateExport, onlyNew: Bool = false) async {
    await add(export.syncAnalyses(entries, onlyNew: onlyNew))
  }
}

/// Shows the screens, keeps the graph in step with the answers and the profile, and syncs.
struct GraphScreens: ViewModifier {
  @ObservedObject var model: AppModel
  @ObservedObject var graph: OnDeviceGraph
  let export: LocalRelateExport
  @Environment(\.scenePhase) private var scenePhase
  /// Kept while the app runs, so answers in progress survive closing the sheet.
  @StateObject private var draft = AnamnesisDraft()

  func body(content: Content) -> some View {
    content
      .sheet(item: $model.graphScreen) { screen in
        NavigationStack {
          Group {
            switch screen {
            case .anamnesis: NeedsGraph(model: model, graph: graph) { AnamnesisPhoneView(model: model, graph: graph, draft: draft) }
            case .letter: NeedsGraph(model: model, graph: graph) { DoctorLetterPhoneView(graph: graph) }
            case .analyses: AnalysesView(entries: model.entries)
            }
          }
          .toolbar {
            ToolbarItem(placement: .cancellationAction) {
              Button("Done") { model.graphScreen = nil }
                .accessibilityIdentifier("graph-screen-done")
            }
          }
        }
      }
      .onChange(of: model.profile, initial: true) { _, profile in
        Task { await graph.setPerson(profile, reports: model.reports) }
      }
      .onChange(of: model.entries, initial: true) { _, entries in
        Task {
          await graph.setEntries(entries)
          await model.syncAnalyses(with: export, onlyNew: true)
        }
      }
      .onChange(of: model.erased) { _, _ in draft.reset() }
      .onChange(of: scenePhase) { _, phase in
        if phase == .active { Task { await model.syncAnalyses(with: export) } }
      }
  }
}

/// The graph is what these screens read; without it, they offer to switch it on.
private struct NeedsGraph<Content: View>: View {
  @ObservedObject var model: AppModel
  @ObservedObject var graph: OnDeviceGraph
  @ViewBuilder let content: () -> Content

  var body: some View {
    if graph.enabled {
      content()
    } else {
      ContentUnavailableView {
        Label("The health graph is off", systemImage: "point.3.connected.trianglepath.dotted")
      } description: {
        Text("This screen reads the graph that Klarbefund keeps on this iPhone. It is built here from your reports and never sent anywhere.")
      } actions: {
        Button("Switch the graph on") {
          Task { await graph.setEnabled(true, reports: model.reports) }
        }
        .buttonStyle(.borderedProminent)
        .accessibilityIdentifier("graph-switch-on")
      }
    }
  }
}

#endif  // RISK_OVERVIEW
