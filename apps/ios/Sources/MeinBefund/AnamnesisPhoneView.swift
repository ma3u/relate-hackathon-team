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

/// The state behind the Anamnesis screen: HealthGraph's `AnamnesisForm`, the same the Mac shows.
@MainActor
final class AnamnesisDraft: ObservableObject {
  @Published var form = AnamnesisForm()
  @Published private(set) var loaded = false
  @Published var problem: String?
  @Published var message: String?
  @Published var failed = false

  func reset() {
    form = AnamnesisForm()
    loaded = false
    message = nil
  }

  func reload() async {
    let language = GraphScreen.language
    do {
      form.apply(try await OnDeviceGraph.reading { try AnamnesisForm.plans(of: $0, language: language) })
      problem = nil
    } catch {
      problem = String(describing: error)
    }
    loaded = true
  }

  /// Keeps one sitting: sealed on this phone first, then in the graph (`GraphScreens`).
  func save(_ questionnaire: String, _ answers: JSONObject, to model: AppModel) async {
    do {
      let entry = try HealthEntry(questionnaire: questionnaire, answers: answers, source: "iphone-app")
      failed = await !model.add([entry])
      message = failed ? nil : String(localized: "Answers stored on this iPhone: \(entry.answers?.count ?? 0)")
      if !failed, questionnaire == Anamnesis.questionnaireId { form.clearPlanAnswers() }
    } catch {
      failed = true
      message = String(localized: "Not stored: \(String(describing: error))")
    }
  }

  func choice(_ key: String, _ p: String?) -> Binding<Set<String>> {
    Binding(get: { self.form.choice(key, p) }, set: { self.form.setChoice(key, p, $0) })
  }

  func words(_ key: String, _ p: String?) -> Binding<String> {
    Binding(get: { self.form.words(key, p) }, set: { self.form.setWords(key, p, $0) })
  }
}

/// The anamnesis on the iPhone: what stands out in the person's values and only the questions it
/// leaves, then the validated protocols one at a time, prefilled from earlier answers and the profile.
struct AnamnesisPhoneView: View {
  @ObservedObject var model: AppModel
  @ObservedObject var graph: OnDeviceGraph
  @ObservedObject var draft: AnamnesisDraft

  var body: some View {
    List {
      if let problem = draft.problem {
        Label(problem, systemImage: "exclamationmark.triangle").foregroundStyle(.secondary)
      } else if !draft.loaded {
        ProgressView()
      } else {
        Section {
          NavigationLink {
            ValuesPane(model: model, draft: draft)
          } label: {
            row(
              String(localized: "From your values"),
              draft.form.questions.isEmpty
                ? String(localized: "Nothing open") : String(localized: "Open questions: \(draft.form.questions.count)"),
              "waveform.path.ecg")
          }
          .accessibilityIdentifier("anamnesis-values")
        } footer: {
          Text("Only what your lab values and Apple Watch data cannot tell. Your answers appear in your doctor's letter.")
        }
        Section {
          ForEach(draft.form.protocols) { p in
            NavigationLink {
              ProtocolPane(model: model, draft: draft, id: p.id)
            } label: {
              row(p.name, p.status, p.answered ? "checkmark.circle" : "list.bullet.clipboard")
            }
            .accessibilityIdentifier("anamnesis-\(p.id)")
          }
        } header: {
          Text("Protocols")
        } footer: {
          Text("Your answers are encrypted on this iPhone. They go to your Mac only if you switch on the sync under Export to my Mac.")
        }
      }
    }
    .navigationTitle("Anamnesis")
    .navigationBarTitleDisplayMode(.inline)
    .task(id: graph.version) { await draft.reload() }
  }

  private func row(_ title: String, _ detail: String, _ symbol: String) -> some View {
    Label {
      VStack(alignment: .leading, spacing: 2) {
        Text(title)
        Text(detail).font(.footnote).foregroundStyle(.secondary)
      }
    } icon: {
      Image(systemName: symbol)
    }
  }
}

private struct ValuesPane: View {
  @ObservedObject var model: AppModel
  @ObservedObject var draft: AnamnesisDraft

  var body: some View {
    Form {
      if !draft.form.findings.isEmpty {
        Section("What stands out") { ForEach(draft.form.findings, id: \.self) { Text($0) } }
      }
      if draft.form.questions.isEmpty {
        Section {
          Label("Your data and your earlier answers answer everything this plan asks.", systemImage: "checkmark.circle")
            .foregroundStyle(.secondary)
        }
      }
      ForEach(draft.form.questions) { q in
        QuestionSection(question: q, selected: draft.choice(q.key, nil), text: draft.words(q.key, nil))
      }
      if !draft.form.known.isEmpty {
        Section("Already known, not asked again") {
          ForEach(draft.form.known, id: \.self) { Text($0).font(.callout).foregroundStyle(.secondary) }
        }
      }
    }
    .safeAreaInset(edge: .bottom) {
      SaveBar(title: Text("Save answers"), enabled: draft.form.hasAnswers, draft: draft) {
        await draft.save(Anamnesis.questionnaireId, draft.form.planAnswers(), to: model)
      }
    }
    .navigationTitle("From your values")
    .navigationBarTitleDisplayMode(.inline)
    .onAppear { draft.message = nil }
  }
}

private struct ProtocolPane: View {
  @ObservedObject var model: AppModel
  @ObservedObject var draft: AnamnesisDraft
  let id: String

  var body: some View {
    if let p = draft.form.protocols.first(where: { $0.id == id }) {
      Form {
        Section {
          if let title = p.title, title != p.name { Text(title).font(.headline) }
          if let why = p.why { Text(why) }
          Text(p.status).font(.callout).foregroundStyle(.secondary)
            .accessibilityIdentifier("protocol-status")
        } footer: {
          if let source = p.source { Text(source) }
        }
        ForEach(p.items.filter { draft.form.enabled($0, in: id) }) { q in
          QuestionSection(question: q, selected: draft.choice(q.key, id), text: draft.words(q.key, id))
        }
        Section {
        } footer: {
          Text("Checked and stored encrypted on this iPhone, coded with SNOMED CT where a code exists.")
        }
      }
      .safeAreaInset(edge: .bottom) {
        SaveBar(title: Text("Save \(p.name)"), enabled: draft.form.hasAnswers(id), draft: draft) {
          await draft.save(id, draft.form.protocolAnswers(id), to: model)
        }
      }
      .navigationTitle(p.name)
      .navigationBarTitleDisplayMode(.inline)
      .onAppear { draft.message = nil }
    }
  }
}

/// One question: its options as rows to tick (one or several), and the person's own words.
private struct QuestionSection: View {
  let question: AnamnesisForm.Question
  @Binding var selected: Set<String>
  @Binding var text: String

  var body: some View {
    Section {
      Text(question.text).font(.body.weight(.semibold))
      if question.month {
        TextField("Year and month, e.g. 2024-03", text: $text).keyboardType(.numbersAndPunctuation)
      } else {
        ForEach(question.options, id: \.code) { option($0) }
        TextField("In your own words (optional)", text: $text, axis: .vertical)
      }
    } footer: {
      if let from = question.prefilled { Text("Prefilled from \(from)") }
    }
  }

  private func option(_ o: AnamnesisForm.Option) -> some View {
    let on = selected.contains(o.code)
    let symbol = question.multiple
      ? (on ? "checkmark.square.fill" : "square") : (on ? "largecircle.fill.circle" : "circle")
    return Button {
      if question.multiple {
        if on { selected.remove(o.code) } else { selected.insert(o.code) }
      } else {
        selected = on ? [] : [o.code]
      }
    } label: {
      Label {
        Text(o.label).foregroundStyle(Color.primary)
      } icon: {
        Image(systemName: symbol).foregroundStyle(on ? Color.accentColor : .secondary)
      }
    }
    .accessibilityAddTraits(on ? .isSelected : [])
    .accessibilityIdentifier("answer-\(question.linkId)-\(o.code)")
  }
}

/// The save button and its result, always in view: the forms are long, and a result below the
/// button would be out of sight.
private struct SaveBar: View {
  let title: Text
  let enabled: Bool
  @ObservedObject var draft: AnamnesisDraft
  let action: () async -> Void
  @State private var saving = false

  var body: some View {
    VStack(spacing: 8) {
      if let message = draft.message {
        Label {
          Text(message).accessibilityIdentifier("anamnesis-message")
        } icon: {
          Image(systemName: draft.failed ? "xmark.octagon" : "checkmark.circle.fill").accessibilityHidden(true)
        }
        .font(.callout)
        .foregroundStyle(draft.failed ? .red : .green)
      }
      Button {
        saving = true
        Task {
          await action()
          saving = false
        }
      } label: {
        title.frame(maxWidth: .infinity)
      }
      .buttonStyle(.borderedProminent)
      .controlSize(.large)
      .disabled(!enabled || saving)
      .accessibilityIdentifier("anamnesis-save")
    }
    .padding(.horizontal)
    .padding(.vertical, 8)
    .background(.bar)
  }
}

#endif  // RISK_OVERVIEW
