import Foundation
import Security

/// Who may read the health graph through the helper (klarbefund-mcp).
///
/// Any program on this Mac can start the helper, and the helper can read the graph's snapshot
/// while Klarbefund for Mac is open: a confused deputy. So before it reads anything, the helper
/// works out which program started it, from its parent processes and their code signatures, and
/// asks Klarbefund for Mac. The app asks the person ("Allow Claude Desktop to read your health
/// graph?") and answers through the app group. A signed app is remembered by its signature, in the
/// app's own storage, which the helper cannot write; anything else is asked again next session.
enum ClientAccess {
  /// A process on the way from the helper up to the app that started it.
  struct Proc: Equatable {
    var pid: Int32
    var path: String
    /// The signing team, when the code is validly signed by a team (Developer ID or App Store).
    var team: String?
  }

  /// The program asking, as the person sees it.
  struct Client: Codable, Equatable {
    var name: String
    /// The app the program runs in, or was started from (Terminal, an editor …).
    var app: String?
    /// The signing team, when the client is a signed app.
    var team: String?
    /// What a remembered "Allow" is keyed by: the team and the app's bundle name. Nil for a program
    /// that is not a signed app: it is asked again each session.
    var key: String?
    var signed: Bool { key != nil }
  }

  /// Makers the prompt names in words; any other team is shown by its ID.
  static let knownTeams = ["Q6L2SF6YDW": "Anthropic"]

  static func maker(_ team: String?) -> String {
    guard let team else { return "" }
    return knownTeams[team].map { "\($0), \(team)" } ?? team
  }

  // ── which program is it ──────────────────────────────────────────────────────────────────

  /// The outermost `.app` bundle a path lies in ("/Applications/Claude.app" for its helpers too).
  static func appBundle(_ path: String) -> String? {
    guard let r = path.range(of: ".app/") else { return path.hasSuffix(".app") ? path : nil }
    return String(path[..<r.lowerBound]) + ".app"
  }

  static func appName(_ bundle: String) -> String {
    ((bundle as NSString).lastPathComponent as NSString).deletingPathExtension
  }

  /// `chain[0]` is the helper's parent, then its parent, up to launchd. The client is the first app
  /// on the way up. It counts as that app only if every process between it and the helper lies in
  /// the same bundle and is signed by the same team (Claude Desktop starts MCP servers through its
  /// own signed launcher); anything else, such as `node` started from Terminal, is "a program
  /// started from" that app, and is not remembered.
  static func classify(_ chain: [Proc]) -> Client {
    guard let first = chain.first else { return Client(name: "an unknown program") }
    let own = (first.path as NSString).lastPathComponent
    guard let i = chain.firstIndex(where: { $0.path.contains(".app/Contents/MacOS/") }),
      let bundle = appBundle(chain[i].path)
    else { return Client(name: own) }
    let app = appName(bundle)
    let team = chain[i].team
    let inside = chain[..<i].allSatisfy { p in
      appBundle(p.path) == bundle && p.team != nil && p.team == team
    }
    guard inside, let team else { return Client(name: own, app: app) }
    return Client(name: app, app: app, team: team, key: "\(team)|\((bundle as NSString).lastPathComponent)")
  }

  /// The parent chain of this process, read from the kernel and the code signatures (at most 12).
  static func ancestry() -> [Proc] {
    var out: [Proc] = []
    var pid = getppid()
    while pid > 1, out.count < 12 {
      out.append(Proc(pid: pid, path: path(of: pid) ?? "", team: team(of: pid)))
      guard let next = parent(of: pid), next != pid else { break }
      pid = next
    }
    return out
  }

  private static func parent(of pid: Int32) -> Int32? {
    var info = kinfo_proc()
    var size = MemoryLayout<kinfo_proc>.stride
    var mib: [Int32] = [CTL_KERN, KERN_PROC, KERN_PROC_PID, pid]
    guard sysctl(&mib, 4, &info, &size, nil, 0) == 0, size > 0 else { return nil }
    return info.kp_eproc.e_ppid
  }

  private static func path(of pid: Int32) -> String? {
    var buf = [CChar](repeating: 0, count: 4 * Int(MAXPATHLEN))
    guard proc_pidpath(pid, &buf, UInt32(buf.count)) > 0 else { return nil }
    return String(cString: buf)
  }

  /// The team of a running process's code, only if its signature is valid.
  private static func team(of pid: Int32) -> String? {
    var code: SecCode?
    let attrs = [kSecGuestAttributePid: NSNumber(value: pid)] as CFDictionary
    guard SecCodeCopyGuestWithAttributes(nil, attrs, [], &code) == errSecSuccess, let code,
      SecCodeCheckValidity(code, [], nil) == errSecSuccess
    else { return nil }
    var staticCode: SecStaticCode?
    guard SecCodeCopyStaticCode(code, [], &staticCode) == errSecSuccess, let staticCode else { return nil }
    var info: CFDictionary?
    guard SecCodeCopySigningInformation(staticCode, SecCSFlags(rawValue: kSecCSSigningInformation), &info) == errSecSuccess,
      let dict = info as? [String: Any]
    else { return nil }
    return dict[kSecCodeInfoTeamIdentifier as String] as? String
  }

  // ── asking the app ───────────────────────────────────────────────────────────────────────

  /// `Access/requests/<id>.json` holds the client; the app answers in `Access/answers/<id>` with
  /// "allow" or "deny". Both live in the app group, which other programs cannot read without the
  /// system asking the person.
  static func requests(in container: URL) -> URL { container.appendingPathComponent("Access/requests", isDirectory: true) }
  static func answers(in container: URL) -> URL { container.appendingPathComponent("Access/answers", isDirectory: true) }

  static func ask(_ client: Client, id: String, in container: URL) throws {
    let dir = requests(in: container)
    try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
    let data = try JSONEncoder().encode(client)
    try data.write(to: dir.appendingPathComponent("\(id).json"), options: .atomic)
  }

  /// "allow", "deny", or nil while the person has not answered.
  static func answer(for id: String, in container: URL) -> String? {
    let file = answers(in: container).appendingPathComponent(id)
    guard let text = try? String(contentsOf: file, encoding: .utf8) else { return nil }
    try? FileManager.default.removeItem(at: file)
    try? FileManager.default.removeItem(at: requests(in: container).appendingPathComponent("\(id).json"))
    return text.trimmingCharacters(in: .whitespacesAndNewlines)
  }

  static func reply(_ id: String, allow: Bool, in container: URL) {
    let dir = answers(in: container)
    try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
    try? Data((allow ? "allow" : "deny").utf8).write(to: dir.appendingPathComponent(id), options: .atomic)
  }
}
