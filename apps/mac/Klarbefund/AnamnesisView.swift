import HealthGraph
import SwiftUI

/// The anamnesis, natively on the Mac: what stands out in your own values and only the questions
/// it leaves (HealthGraph's anamnesis plan), then the validated protocols one at a time, prefilled
/// from your earlier answers and year of birth. Read from Claude's read-only snapshot; saving hands
/// the answers to the app, which checks and stores them in the graph it owns (source "mac-app"). In the
/// app's language: German questions and answers (HealthGraph's German texts) when the Mac prefers German;
/// the answers are stored as before, by linkId and code.
struct AnamnesisView: View {
  @ObservedObject var model: AppModel
  @ObservedObject var state: AnamnesisState

  enum Pane: Hashable {
    case values
    case protocolId(String)
  }

  @State private var pane: Pane = .values

  var body: some View {
    HStack(spacing: 0) {
      scrolling { sidebar.padding(12) }.frame(width: 270)
      Divider()
      scrolling { detail.padding(20).frame(maxWidth: 760, alignment: .leading) }
        .frame(maxWidth: .infinity, alignment: .topLeading)
    }
    .frame(minWidth: 900, minHeight: 600)
    .task(id: model.snapshotVersion) { state.reload() }
  }

  /// ImageRenderer draws no scroll view: the docs render lays the content out directly.
  @ViewBuilder private func scrolling<V: View>(@ViewBuilder _ content: () -> V) -> some View {
    if renderingForDocs {
      let view = content()
      GeometryReader { g in  // top-left, cut at the window's bottom edge as a scroll view would
        view.fixedSize(horizontal: false, vertical: true).frame(width: g.size.width, alignment: .topLeading)
      }
      .clipped()
    } else {
      ScrollView(.vertical) { content().frame(maxWidth: .infinity, alignment: .leading) }
    }
  }

  // MARK: Sidebar

  @ViewBuilder private var sidebar: some View {
    VStack(alignment: .leading, spacing: 4) {
      Text("Anamnesis").font(.title2.bold()).padding(.bottom, 6)
      entry(.values, String(localized: "From your values"), detail: state.questions.isEmpty
        ? String(localized: "Nothing open") : String(localized: "\(state.questions.count) open questions"),
        symbol: "waveform.path.ecg")
      Text("Protocols").font(.caption.weight(.semibold)).foregroundStyle(.secondary).padding(.top, 10)
      ForEach(state.protocols, id: \.id) { p in
        entry(.protocolId(p.id), p.name, detail: p.status, symbol: p.answered ? "checkmark.circle" : "list.bullet.clipboard")
      }
    }
  }

  @ViewBuilder private func entry(_ target: Pane, _ title: String, detail: String, symbol: String) -> some View {
    let row = HStack(alignment: .firstTextBaseline, spacing: 8) {
      Image(systemName: symbol).frame(width: 18)
      VStack(alignment: .leading, spacing: 1) {
        Text(title).lineLimit(2)
        Text(detail).font(.caption).foregroundStyle(.secondary)
      }
      Spacer(minLength: 0)
    }
    .padding(.horizontal, 8).padding(.vertical, 6)
    .background(pane == target ? Color.accentColor.opacity(0.18) : .clear, in: RoundedRectangle(cornerRadius: 7))
    .contentShape(Rectangle())
    if renderingForDocs {
      row
    } else {
      Button { pane = target } label: { row }.buttonStyle(.plain)
    }
  }

  // MARK: Detail

  @ViewBuilder private var detail: some View {
    if let problem = state.problem {
      Label(problem, systemImage: "exclamationmark.triangle").foregroundStyle(.secondary)
    } else {
      switch pane {
      case .values: valuesPane
      case .protocolId(let id):
        if let p = state.protocols.first(where: { $0.id == id }) { protocolPane(p) }
      }
    }
  }

  @ViewBuilder private var valuesPane: some View {
    VStack(alignment: .leading, spacing: 16) {
      VStack(alignment: .leading, spacing: 4) {
        Text("From your values").font(.title2.bold())
        Text("Only what your lab values and Apple Watch data cannot tell. Your answers are stored in your health graph and appear in your doctor's letter.")
          .foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
      }
      if !state.findings.isEmpty {
        Card(title: "What stands out", symbol: "exclamationmark.circle") {
          ForEach(state.findings, id: \.self) { Text($0).fixedSize(horizontal: false, vertical: true) }
        }
      }
      if !state.known.isEmpty {
        Card(title: "Already known, not asked again", symbol: "checkmark.seal") {
          ForEach(state.known, id: \.self) {
            Text($0).font(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
          }
        }
      }
      if state.questions.isEmpty {
        Label("Your data and your earlier answers answer everything this plan asks.", systemImage: "checkmark.circle")
          .foregroundStyle(.secondary)
      }
      ForEach(state.questions) { q in
        QuestionCard(question: q, selected: binding(q.key), text: textBinding(q.key))
      }
      if !state.questions.isEmpty {
        SaveRow(title: "Save answers", enabled: state.hasAnswers, message: state.message, failed: state.failed) {
          state.saveValues(model)
        }
      }
    }
  }

  @ViewBuilder private func protocolPane(_ p: AnamnesisState.ProtocolForm) -> some View {
    VStack(alignment: .leading, spacing: 16) {
      VStack(alignment: .leading, spacing: 4) {
        Text(p.name).font(.title2.bold())
        if let title = p.title, title != p.name { Text(title).foregroundStyle(.secondary) }
        if let why = p.why { Text(why).fixedSize(horizontal: false, vertical: true).padding(.top, 4) }
        Text(p.status).font(.callout).foregroundStyle(.secondary)
      }
      ForEach(p.items.filter { state.enabled($0, in: p.id) }) { q in
        QuestionCard(question: q, selected: binding(q.key, protocolId: p.id), text: textBinding(q.key, protocolId: p.id))
      }
      SaveRow(title: "Save \(p.name)", enabled: state.hasAnswers(p.id), message: state.message, failed: state.failed) {
        state.saveProtocol(p.id, model)
      }
      if let source = p.source {
        Text(source).font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
      }
    }
  }

  private func binding(_ key: String, protocolId: String? = nil) -> Binding<Set<String>> {
    Binding(get: { state.choice(key, protocolId) }, set: { state.setChoice(key, protocolId, $0) })
  }

  private func textBinding(_ key: String, protocolId: String? = nil) -> Binding<String> {
    Binding(get: { state.words(key, protocolId) }, set: { state.setWords(key, protocolId, $0) })
  }
}

// MARK: The state behind the window

/// HealthGraph's `AnamnesisForm`, read from the snapshot and saved through the app.
@MainActor
final class AnamnesisState: ObservableObject {
  /// The Anamnesis window's state, kept while the app runs so answers in progress survive closing it.
  static let shared = AnamnesisState()

  typealias Option = AnamnesisForm.Option
  typealias Question = AnamnesisForm.Question
  typealias ProtocolForm = AnamnesisForm.ProtocolForm

  /// The snapshot to read: Claude's, or a synthetic store for the docs render.
  let source: URL?
  let today: String?

  @Published private var form = AnamnesisForm()
  @Published var problem: String?
  @Published var message: String?
  /// The last save was refused (the message says why).
  @Published var failed = false

  init(source: URL? = Paths.snapshot, today: String? = nil) {
    self.source = source
    self.today = today
  }

  var findings: [String] { form.findings }
  var known: [String] { form.known }
  var questions: [Question] { form.questions }
  var protocols: [ProtocolForm] { form.protocols }

  func choice(_ key: String, _ p: String?) -> Set<String> { form.choice(key, p) }
  func setChoice(_ key: String, _ p: String?, _ v: Set<String>) { form.setChoice(key, p, v) }
  func words(_ key: String, _ p: String?) -> String { form.words(key, p) }
  func setWords(_ key: String, _ p: String?, _ v: String) { form.setWords(key, p, v) }
  var hasAnswers: Bool { form.hasAnswers }
  func hasAnswers(_ p: String) -> Bool { form.hasAnswers(p) }
  func enabled(_ q: Question, in p: String) -> Bool { form.enabled(q, in: p) }

  func reload() {
    let language = AppLanguage.current
    do {
      let plans = try Snapshot.read(source) { try AnamnesisForm.plans(of: $0, today: today, language: language) }
      problem = nil
      form.apply(plans)
    } catch {
      problem = "\(error)"
    }
  }

  /// Hands the plan's answers to the app.
  func saveValues(_ model: AppModel) {
    if report(model.storeAnamnesis(form.planAnswers())) { form.clearPlanAnswers() }
  }

  /// Hands one protocol's answers to the app.
  func saveProtocol(_ id: String, _ model: AppModel) {
    report(model.storeProtocol(id, form.protocolAnswers(id), source: "mac-app", from: "the Anamnesis window"))
  }

  @discardableResult private func report(_ result: [String: Any]) -> Bool {
    failed = result["ok"] as? Bool != true
    message = failed
      ? String(localized: "Not stored: \(result["error"] as? String ?? String(localized: "unknown error"))")
      : result["message"] as? String
    return !failed
  }
}

// MARK: Pieces

private struct Card<Content: View>: View {
  let title: LocalizedStringKey, symbol: String
  @ViewBuilder var content: Content
  var body: some View {
    VStack(alignment: .leading, spacing: 6) {
      Label(title, systemImage: symbol).font(.headline)
      content
    }
    .padding(12).frame(maxWidth: .infinity, alignment: .leading)
    .background(.background.secondary, in: RoundedRectangle(cornerRadius: 10))
  }
}

/// One question: its options as rows to tick (one or several), and the person's own words.
private struct QuestionCard: View {
  let question: AnamnesisState.Question
  @Binding var selected: Set<String>
  @Binding var text: String

  var body: some View {
    VStack(alignment: .leading, spacing: 6) {
      Text(question.text).font(.body.weight(.semibold)).fixedSize(horizontal: false, vertical: true)
      if let pre = question.prefilled {
        Label("Prefilled from \(pre)", systemImage: "wand.and.stars").font(.caption).foregroundStyle(.secondary)
      }
      if question.month {
        field(String(localized: "Year and month, e.g. 2024-03"))
      } else {
        ForEach(question.options, id: \.code) { o in option(o) }
        field(String(localized: "In your own words (optional)"))
      }
    }
    .padding(12).frame(maxWidth: .infinity, alignment: .leading)
    .background(.background.secondary, in: RoundedRectangle(cornerRadius: 10))
  }

  @ViewBuilder private func option(_ o: AnamnesisState.Option) -> some View {
    let on = selected.contains(o.code)
    let symbol = question.multiple ? (on ? "checkmark.square.fill" : "square") : (on ? "largecircle.fill.circle" : "circle")
    let row = HStack(spacing: 8) {
      Image(systemName: symbol).foregroundStyle(on ? Color.accentColor : .secondary)
      Text(o.label).fixedSize(horizontal: false, vertical: true)
      Spacer(minLength: 0)
    }
    .padding(.vertical, 3).contentShape(Rectangle())
    if renderingForDocs {
      row
    } else {
      Button {
        if question.multiple {
          if on { selected.remove(o.code) } else { selected.insert(o.code) }
        } else {
          selected = on ? [] : [o.code]
        }
      } label: { row }
      .buttonStyle(.plain)
    }
  }

  @ViewBuilder private func field(_ prompt: String) -> some View {
    if renderingForDocs {  // ImageRenderer draws no text field
      Text(text.isEmpty ? prompt : text).font(.callout).foregroundStyle(text.isEmpty ? .tertiary : .primary)
        .frame(maxWidth: .infinity, alignment: .leading).padding(6)
        .overlay(RoundedRectangle(cornerRadius: 6).stroke(.quaternary))
    } else {
      TextField(prompt, text: $text).textFieldStyle(.roundedBorder)
    }
  }
}

private struct SaveRow: View {
  let title: LocalizedStringKey
  let enabled: Bool
  let message: String?
  let failed: Bool
  let action: () -> Void

  var body: some View {
    VStack(alignment: .leading, spacing: 6) {
      if renderingForDocs {
        Label(title, systemImage: "square.and.arrow.down").padding(.horizontal, 14).padding(.vertical, 7)
          .background(Color.accentColor, in: RoundedRectangle(cornerRadius: 7)).foregroundStyle(.white)
      } else {
        Button(action: action) { Label(title, systemImage: "square.and.arrow.down") }
          .controlSize(.large).buttonStyle(.borderedProminent).disabled(!enabled)
      }
      Text("Checked and stored in your health graph on this Mac, coded with SNOMED CT where a code exists. Nothing is uploaded.")
        .font(.caption).foregroundStyle(.secondary)
      if let message {
        Label(message, systemImage: failed ? "xmark.octagon" : "checkmark.circle.fill")
          .foregroundStyle(failed ? .red : .green).textSelection(.enabled)
      }
    }
  }
}
