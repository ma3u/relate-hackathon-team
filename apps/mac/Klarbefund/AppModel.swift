import AppKit
import Foundation
import HealthGraph
import HealthGraphReceiver

/// The language Klarbefund for Mac speaks: German when the Mac prefers German, else English (the app's
/// localizations are en and de). The HealthGraph library writes the anamnesis, the protocols and the
/// doctor's letter in it; the window texts come from Localizable.strings the same way.
enum AppLanguage {
  static var current: DoctorLetter.Language {
    DoctorLetter.Language(locale: Locale(identifier: Bundle.main.preferredLocalizations.first ?? "en"))
  }

  /// A date as the app's language writes it (YYYY-MM-DD in English, DD.MM.YYYY in German).
  static func day(_ iso: String) -> String { current == .de ? German.date(iso) : String(iso.prefix(10)) }
}

/// A text that is not a literal (a catalog title, a client's name), looked up in Localizable.strings.
func loc(_ key: String) -> String { Bundle.main.localizedString(forKey: key, value: key, table: nil) }

/// Where Klarbefund for Mac keeps things. Everything is inside the app's sandbox,
/// except the read-only snapshot for Claude, which lives in the app-group
/// container that the MCP helper shares, and only while the app is open.
enum Paths {
  static let appGroup = "38R8Z4P7S8.red.mabu.meinbefund"
  static var data: URL {
    FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
      .appendingPathComponent("HealthGraph", isDirectory: true)
  }
  static var store: URL { data.appendingPathComponent("health.rl") }
  static var sealed: URL { data.appendingPathComponent("health.rl.sealed") }
  /// Where versions before build 21 kept the pairing as files; it is in the keychain now (PairingKeychain).
  static var identity: URL { data.appendingPathComponent("pairing", isDirectory: true) }
  static var snapshotDir: URL? {
    FileManager.default.containerURL(forSecurityApplicationGroupIdentifier: appGroup)?
      .appendingPathComponent("Snapshot", isDirectory: true)
  }
  static var snapshot: URL? { snapshotDir?.appendingPathComponent("health.rl") }
  /// Touched every few seconds while the graph is open. The MCP helper serves the snapshot only while
  /// it is fresh, so a snapshot a crash left behind is never read and is removed (Snapshot.alive).
  static var heartbeat: URL? { snapshotDir?.appendingPathComponent("open") }
  /// Anamnesis answers the MCP helper hands over (AnamnesisInbox); the app stores them.
  static var inbox: URL? {
    FileManager.default.containerURL(forSecurityApplicationGroupIdentifier: appGroup)?
      .appendingPathComponent("Inbox", isDirectory: true)
  }
}

/// Reads of Claude's read-only snapshot from inside the app (the counts, the 3D view, the doctor's letter,
/// the anamnesis window), one at a time: Relate allows one open handle per store per process.
enum Snapshot {
  private static let lock = NSLock()

  static func read<T>(_ path: URL? = Paths.snapshot, _ body: (HealthStore) throws -> T) throws -> T {
    guard let path, FileManager.default.fileExists(atPath: path.path) else { throw Missing() }
    lock.lock()
    defer { lock.unlock() }
    return try body(try HealthStore(path: path.path, readOnly: true))
  }

  struct Missing: Error, CustomStringConvertible {
    var description: String { String(localized: "Your health graph is not open yet. Send your reports from the iPhone first.") }
  }
}

struct GraphCounts: Equatable {
  var reports = 0, values = 0, weeks = 0, codes = 0, ranges = 0
  var questions: [QuestionForMe] = []
}

/// One clinical question and whether it concerns the person ("Also mich", HealthStore.questionsForMe).
struct QuestionForMe: Equatable, Identifiable {
  let id: String, topic: String, status: String, why: String, note: String

  /// `language` .de shows the German topic, note and answer labels (german.py); the stored English otherwise.
  init(_ row: [String: String], language: DoctorLetter.Language = AppLanguage.current) {
    id = row["question"] ?? ""
    status = row["status"] ?? "unknown"
    func value(_ key: String) -> String? { row[key].flatMap { $0.isEmpty ? nil : $0 } }  // null reads as ""
    func list(_ key: String) -> [String] {  // a list reads as "[a, b]"
      (row[key] ?? "").trimmingCharacters(in: CharacterSet(charactersIn: "[]")).components(separatedBy: ", ")
        .filter { !$0.isEmpty }
    }
    let de = language == .de
    topic = (de ? German.clinicalQuestion(id, "topic") : nil) ?? value("topic") ?? id
    note = (de ? German.clinicalQuestion(id, "note") : nil) ?? row["note"] ?? ""
    var labels = list("answer")
    if de, let link = value("answerLink"),
       let german = German.labels(link, codes: list("answerCodes"), english: labels) { labels = german }
    let answer = labels.joined(separator: ", ")
    why = [value("age").map { String(localized: "age about \($0)") },
           answer.isEmpty ? nil : String(localized: "your answer: \(answer)"),
           value("measured").map { String(localized: "measured on \(de ? German.date($0) : String($0.prefix(10)))") }]
      .compactMap { $0 }.joined(separator: "; ")
  }
}

@MainActor
final class AppModel: ObservableObject {
  static let shared = AppModel()

  @Published var link: String?
  @Published var qr: NSImage?
  @Published var address = ""
  /// The pairing dates from before issue #75: its certificate is on the 256-bit curve P-256.
  @Published var pairingOnOldCurve = false
  @Published var counts = GraphCounts()
  @Published var lastReceived: Date?
  @Published var activity: [String] = []
  @Published var problem: String?
  @Published var claudeMessage: String?
  /// A program that asks to read the health graph through the helper, waiting for the user's answer.
  @Published var accessPrompt: AccessPrompt?
  /// Signed apps the user let read the graph, by ClientAccess key → name. Kept in the app's own
  /// defaults, which the helper cannot write.
  @Published private(set) var allowedClients: [String: String] =
    UserDefaults.standard.dictionary(forKey: "access.allowed") as? [String: String] ?? [:]
  /// Counts up each time Claude's snapshot is refreshed, so the windows that read it reload.
  @Published var snapshotVersion = 0

  private var server: ReceiverServer?
  private var refresh: Task<Void, Never>?
  private var inboxTimer: Timer?
  private var accessTimer: Timer?
  private var started = false

  /// Opens the sealed graph, prepares it, and starts receiving from the paired iPhone.
  func start() {
    guard !started else { return }
    started = true
    do {
      try FileManager.default.createDirectory(at: Paths.data, withIntermediateDirectories: true)
      // A snapshot a crash left behind goes before anything else; it is made afresh below. (The inbox
      // stays: guideline files written while the app was closed wait there.)
      if let snap = Paths.snapshotDir { try? FileManager.default.removeItem(at: snap) }
      Self.excludeFromBackup()
      try Seal.open(sealed: Paths.sealed, into: Paths.store)
      do {  // schema and the knowledge layer, then release the store for the receiver
        let store = try HealthStore(path: Paths.store.path)
        try store.initSchema()
        try store.seedKnowledge()
        try store.seedProtocols()  // the anamnesis protocols' category, questions and SNOMED CT codes
      }
      try startReceiver()
      scheduleRefresh(after: 0)
      // Anamnesis answers from Claude: stored by the app, which owns the graph (every 3 s while open).
      inboxTimer = Timer.scheduledTimer(withTimeInterval: 3, repeats: true) { _ in
        Task { @MainActor in
          AppModel.shared.applyInbox()
          Self.beat()
        }
      }
      // A program asking to read the graph (ClientAccess): answered within a second.
      accessTimer = Timer.scheduledTimer(withTimeInterval: 1, repeats: true) { _ in
        Task { @MainActor in AppModel.shared.checkAccess() }
      }
    } catch {
      problem = String(localized: "Klarbefund could not open your health graph: \(String(describing: error))")
    }
  }

  /// The pairing's storage: the keychain, with the files an earlier version wrote moved over once. If
  /// the keychain refuses the move, the files stay and are used, so the paired iPhone keeps working.
  private func pairingStorage() -> IdentityStorage {
    let keychain = PairingKeychain()
    do {
      try keychain.adopt(files: Paths.identity)
      return keychain
    } catch {
      NSLog("pairing stays in files: \(error)")
      return FileIdentityStorage(Paths.identity)
    }
  }

  /// Starts the HTTPS receiver with the pairing identity and shows its QR code.
  private func startReceiver() throws {
    address = Network.lanAddress()
    let identity = try Identity.ensure(storage: pairingStorage(), host: address)
    pairingOnOldCurve = !identity.isP384
    let name = Network.hostName
    let core = ReceiverCore(store: Paths.store, token: identity.token, name: name) { line in
      Task { @MainActor in AppModel.shared.received(line) }
    }
    let server = try ReceiverServer(core: core, identity: identity)
    var bound: Int?
    for candidate in 8787...8797 where bound == nil { bound = try? server.start(port: candidate) }
    let port = try bound ?? server.start(port: 0)
    self.server = server
    let link = Pairing.link(
      url: "https://\(address):\(port)", token: identity.token, fingerprint: identity.fingerprint,
      name: name, store: Paths.store.lastPathComponent)
    self.link = link
    qr = QRCode(link)?.png(scale: 10, border: 2).flatMap { NSImage(data: $0) }
  }

  /// A new certificate, key and token: the code shown before, and any iPhone paired with it, stop
  /// working. For when someone else may have seen the code or the Mac's files. The graph stays as it is.
  func pairAgain() {
    guard started else { return }
    server?.stop()
    server = nil
    link = nil
    qr = nil
    lastReceived = nil
    do {
      try Identity.forget(storage: pairingStorage())
      try startReceiver()
      activity.insert(String(localized: "New pairing code: scan it with the iPhone."), at: 0)
    } catch {
      problem = String(localized: "Klarbefund could not make a new pairing code: \(String(describing: error))")
    }
  }

  /// Stores the anamnesis answers waiting in the inbox, then refreshes Claude's snapshot.
  func applyInbox() {
    guard let inbox = Paths.inbox,
      let waiting = try? FileManager.default.contentsOfDirectory(atPath: inbox.path),
      AnamnesisInbox.waiting(waiting)
    else { return }
    do {
      let store = try HealthStore(path: Paths.store.path)
      for line in AnamnesisInbox.apply(from: inbox, to: store) { received(line) }
    } catch {
      NSLog("anamnesis inbox: \(error)")  // the store is busy (a transfer): the next tick tries again
    }
  }

  /// Stores one protocol's answers given in the 3D view, then refreshes the snapshot. Returns what the
  /// page shows: {ok, message} or {ok: false, error}.
  func storeFromView(_ protocolId: String, _ answers: [String: Any]) -> [String: Any] {
    storeProtocol(protocolId, answers, source: "graph3d", from: String(localized: "the 3D view"))
  }

  /// Stores one protocol's answers (the 3D view, the Anamnesis window), then refreshes the snapshot.
  func storeProtocol(_ protocolId: String, _ answers: [String: Any], source: String, from place: String)
    -> [String: Any]
  {
    do {
      let store = try HealthStore(path: Paths.store.path)
      let counts = try store.storeProtocol(protocolId, answers, source: source)
      let n = counts["answers"] as? Int ?? 0
      let de = AppLanguage.current == .de
      let band = (counts["band"] as? String).map { ", " + ((de ? German.band(protocolId, $0) : nil) ?? $0) } ?? ""
      let name = (de ? German.protocolName(protocolId) : nil) ?? counts["name"] as? String ?? protocolId
      received(String(localized: "\(name): \(n) answers stored from \(place)\(band)"))
      return ["ok": true, "message": String(localized: "Stored in your health graph: \(n) answers\(band), coded with SNOMED CT.")]
    } catch {
      return ["ok": false, "error": "\(error)"]
    }
  }

  /// Stores the answers to the anamnesis plan's questions given in the Anamnesis window, then refreshes
  /// the snapshot. Keys and values as `save_anamnesis_answers` takes them.
  func storeAnamnesis(_ answers: [String: Any]) -> [String: Any] {
    do {
      let store = try HealthStore(path: Paths.store.path)
      let counts = try store.storeAnamnesis(answers, source: "mac-app")
      let n = counts["answers"] ?? 0
      received(String(localized: "Anamnesis: \(n) answers stored from the Anamnesis window"))
      return ["ok": true, "message": String(localized: "Stored in your health graph: \(n) answers, linked to the values they are about.")]
    } catch {
      return ["ok": false, "error": "\(error)"]
    }
  }

  /// Stops receiving, removes Claude's snapshot and the inbox, and seals the graph. Quitting, locking
  /// the screen and sleep all come here; `start()` opens it again.
  func stop() {
    guard started else { return }
    started = false
    inboxTimer?.invalidate()
    inboxTimer = nil
    accessTimer?.invalidate()
    accessTimer = nil
    refresh?.cancel()  // a refresh under way must not make the snapshot again
    refresh = nil
    applyInbox()
    server?.stop()
    server = nil
    let fm = FileManager.default
    if let snap = Paths.snapshotDir { try? fm.removeItem(at: snap) }
    if let inbox = Paths.inbox { try? fm.removeItem(at: inbox) }
    do {
      try Seal.close(Paths.store, into: Paths.sealed)
    } catch {
      NSLog("seal failed: \(error)")
      problem = String(localized: "Klarbefund could not seal your health graph: \(String(describing: error))")
    }
  }

  /// Plaintext lives only in these folders, and only while the app is open: none of them belongs in a
  /// Time Machine backup. (The sealed file is in `data` too; its key never leaves this Mac, so a backup
  /// of it could not be opened anywhere else.)
  private static func excludeFromBackup() {
    for case var url? in [Paths.data, Paths.snapshotDir, Paths.inbox] {
      try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
      var values = URLResourceValues()
      values.isExcludedFromBackup = true
      try? url.setResourceValues(values)
    }
  }

  nonisolated private static func beat() {
    guard let dir = Paths.snapshotDir, let beat = Paths.heartbeat,
      FileManager.default.fileExists(atPath: dir.path)
    else { return }
    if !FileManager.default.createFile(atPath: beat.path, contents: nil, attributes: [.posixPermissions: 0o600]) {
      NSLog("heartbeat could not be written")
    }
  }

  func received(_ line: String) {
    activity.insert(line, at: 0)
    if activity.count > 30 { activity.removeLast() }
    lastReceived = Date()
    scheduleRefresh(after: 2)
  }

  /// Copies the graph to Claude's snapshot and recounts it, a moment after the
  /// last write, so the copy is never taken mid-transfer.
  func scheduleRefresh(after seconds: Double) {
    refresh?.cancel()
    refresh = Task.detached(priority: .utility) {
      try? await Task.sleep(nanoseconds: UInt64(seconds * 1_000_000_000))
      guard !Task.isCancelled else { return }
      let counts = Self.snapshotAndCount()
      await MainActor.run {
        if let counts { AppModel.shared.counts = counts }
        AppModel.shared.snapshotVersion += 1
      }
    }
  }

  nonisolated static func snapshotAndCount() -> GraphCounts? {
    guard let dir = Paths.snapshotDir, let snap = Paths.snapshot else { return nil }
    let fm = FileManager.default
    do {
      try fm.createDirectory(at: dir, withIntermediateDirectories: true)
      let tmp = dir.appendingPathComponent("health.rl.new")
      try? fm.removeItem(at: tmp)
      try fm.copyItem(at: Paths.store, to: tmp)
      if fm.fileExists(atPath: snap.path) {
        _ = try fm.replaceItemAt(snap, withItemAt: tmp)
      } else {
        try fm.moveItem(at: tmp, to: snap)
      }
      beat()
      return try Snapshot.read(snap) { g in
        func n(_ cypher: String) -> Int { Int((try? g.rows(cypher: cypher).first?["n"]) ?? "0") ?? 0 }
        return GraphCounts(
          reports: (try? g.count("DiagnosticReport")) ?? 0,
          values: n("MATCH (o:Observation) WHERE o.duplicateOf IS NULL AND coalesce(o.sourceKind, '') <> 'device-weekly-mean' RETURN count(o) AS n"),
          weeks: n("MATCH (o:Observation) WHERE o.sourceKind = 'device-weekly-mean' RETURN count(o) AS n"),
          codes: (try? g.count("LoincCode")) ?? 0,
          ranges: (try? g.count("ReferenceRange")) ?? 0,
          questions: ((try? g.questionsForMe(year: Calendar.current.component(.year, from: Date()))) ?? [])
            .map { QuestionForMe($0) })
      }
    } catch {
      NSLog("snapshot failed: \(error)")
      return nil
    }
  }

  static let connectedVersionKey = "claudeExtensionVersion"

  /// Set when Claude Desktop runs an extension older than this build (or one connected before build 8,
  /// which recorded no version): the extension carries its own copy of the helper, so new tools reach
  /// Claude only when it is installed again.
  var extensionOutdated: Bool {
    UserDefaults.standard.string(forKey: Self.connectedVersionKey) != ClaudeConnect.extensionVersion
  }

  /// While the extension is packed (about two seconds for the helper): the button waits.
  @Published var connecting = false

  func connectClaude() {
    guard !connecting else { return }
    connecting = true
    // The user chose Claude Desktop here: its signed app may read without a second question.
    remember(key: ClaudeConnect.accessKey, name: "Claude")
    claudeMessage = String(localized: "Preparing the extension for Claude Desktop…")
    let icon = NSApp.applicationIconImage?.pngData(size: 512)
    Task.detached(priority: .userInitiated) {
      let result = Result { try ClaudeConnect.makeExtension(icon: icon) }
      await MainActor.run { AppModel.shared.handOver(result) }
    }
  }

  private func handOver(_ result: Result<URL, Error>) {
    defer { connecting = false }
    do {
      try ClaudeConnect.open(try result.get())
      UserDefaults.standard.set(ClaudeConnect.extensionVersion, forKey: Self.connectedVersionKey)
      objectWillChange.send()
      claudeMessage = String(localized: "Claude Desktop is asking to install “Klarbefund Health Graph” \(ClaudeConnect.extensionVersion). Click Install, then start a new chat. If Claude says it is already installed, uninstall it under Settings → Extensions and click Connect again: your health graph is not affected.")
    } catch {
      claudeMessage = "\(error)"
    }
  }
}


// ── who may read the graph (ClientAccess) ────────────────────────────────────
struct AccessPrompt: Identifiable, Equatable {
  let id: String
  let client: ClientAccess.Client
}

extension AppModel {
  private static var container: URL? {
    FileManager.default.containerURL(forSecurityApplicationGroupIdentifier: Paths.appGroup)
  }

  /// Answers the helper's requests: a remembered signed app at once, anything else by asking the
  /// user, one request at a time. Requests nobody answered within ten minutes go.
  func checkAccess() {
    guard let container = Self.container else { return }
    let dir = ClientAccess.requests(in: container)
    let files = (try? FileManager.default.contentsOfDirectory(at: dir, includingPropertiesForKeys: [.contentModificationDateKey])) ?? []
    for file in files where file.pathExtension == "json" {
      let id = file.deletingPathExtension().lastPathComponent
      let age = (try? file.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate).map { -$0.timeIntervalSinceNow } ?? 0
      guard age < 600, let data = try? Data(contentsOf: file),
        let client = try? JSONDecoder().decode(ClientAccess.Client.self, from: data)
      else {
        try? FileManager.default.removeItem(at: file)
        continue
      }
      if let key = client.key, allowedClients[key] != nil {
        ClientAccess.reply(id, allow: true, in: container)
        try? FileManager.default.removeItem(at: file)
      } else if accessPrompt == nil {
        accessPrompt = AccessPrompt(id: id, client: client)
      }
    }
  }

  func answerAccess(_ prompt: AccessPrompt, allow: Bool) {
    if allow, let key = prompt.client.key { remember(key: key, name: prompt.client.name) }
    if let container = Self.container {
      ClientAccess.reply(prompt.id, allow: allow, in: container)
      try? FileManager.default.removeItem(at: ClientAccess.requests(in: container).appendingPathComponent("\(prompt.id).json"))
    }
    accessPrompt = nil
    activity.insert(allow
      ? String(localized: "Allowed \(prompt.client.name) to read your health graph.")
      : String(localized: "Did not allow \(prompt.client.name) to read your health graph."), at: 0)
  }

  func remember(key: String, name: String) {
    allowedClients[key] = name
    UserDefaults.standard.set(allowedClients, forKey: "access.allowed")
  }

  func forget(key: String) {
    allowedClients[key] = nil
    UserDefaults.standard.set(allowedClients, forKey: "access.allowed")
  }
}
