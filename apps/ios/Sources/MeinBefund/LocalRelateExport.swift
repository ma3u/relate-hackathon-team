/*
 * Copyright (c) 2026 Sopra Steria SE and others
 *
 * This program and the accompanying materials are made available under the
 * terms of the Apache License, Version 2.0 which is available at
 * https://www.apache.org/licenses/LICENSE-2.0.
 *
 * SPDX-License-Identifier: Apache-2.0
 */

import CryptoKit
import Foundation
import struct HealthGraph.HealthEntry
import struct HealthGraph.HealthEntryExchange
import struct HealthGraph.SealedRequest
import Network
import Shared
import UIKit

/// "Export to my Mac (Relate)": the person's reports and Apple Health weekly
/// means go into a local Relate graph on their own Mac, over their own Wi-Fi.
///
/// The Mac's receiver shows a QR code (`klarbefund://relate`). Pairing stores
/// that link in the Keychain (`ThisDeviceOnly`, like the EHDS tokens). Every
/// request goes over a URLSession that accepts exactly the certificate whose
/// SHA-256 the QR code named, so nothing reaches another machine, even on a
/// shared network. Like the EHDS sync, a report is sent again only when its
/// values changed, and the receiver replaces a report rather than adding to it.
@MainActor
final class LocalRelateExport: ObservableObject {
  @Published private(set) var link: LocalRelateLink?
  /// How many values the Mac's graph holds, from the last check.
  @Published private(set) var macObservations: Int?
  @Published private(set) var busy = false
  @Published private(set) var lastResult: String?
  @Published var notice: String?
  /// A `klarbefund://relate` link that arrived from outside the app (a tapped link, another app):
  /// it is paired only after the person confirms the Mac it names. A scanned or pasted code is the
  /// person's own action and pairs at once.
  @Published var offered: LocalRelateLink?
  /// The person's decisions, apart from EHDS: reports, and device trends. Pairing with a new Mac
  /// switches both on: scanning its code is the decision, and the screens before it say so.
  @Published private(set) var sendsReports = false
  @Published private(set) var sendsWearables = false
  /// Year of birth and sex from the profile, for risk scores on the Mac. Off
  /// unless the person switches it on, also after pairing; see `LocalGraphExport.withPerson`.
  @Published private(set) var sendsPerson = false
  /// Anamnesis answers and assessments, in both directions. Off unless the person switches it on, also
  /// after pairing: this is what they said about themselves, not what a laboratory printed.
  @Published private(set) var syncsAnalyses = false
  /// Where the last sync of them stands.
  @Published private(set) var analysesResult: String?
  private var syncing = false
  /// What both sides had after the last exchange, so receiving entries does not start another one.
  private var inStep: Set<String> = []
  /// The profile, kept current by the app; read only when `sendsPerson` is on.
  var person: Profile = .empty
  /// Send over USB cable: where it stands.
  @Published private(set) var usb: USBTransfer = .off
  private var usbListeners: [NWListener] = []
  /// A screenshot's fictional Mac: nothing is ever sent, checked or listened for.
  private var fictional = false
  /// Background time while waiting or sending, so switching to another app
  /// (or the screen locking) right after tapping does not end the transfer.
  private var usbBackground: UIBackgroundTaskIdentifier = .invalid

  enum USBTransfer: Equatable {
    case off, waiting, sending
    case done(String)
    case failed(String)
  }

  // Demo and dev-data launches pair and send under their own keys. Sharing
  // the real ones sent fictional reports and weekly means to a real Mac
  // (Nov 12, 2026): a Simulator paired with the person's own receiver
  // exported its demo data there on the next demo launch.
  private static var demo: String {
    #if DEBUG
      DemoSeed.isRequested ? ".demo" : ""
    #else
      ""
    #endif
  }
  private static var linkTag: String { "red.mabu.meinbefund.relate.link" + demo }
  private static var sentTag: String { "red.mabu.meinbefund.relate.sent" + demo }
  private static var reportsTag: String { "red.mabu.meinbefund.relate.sendsReports" + demo }
  private static var wearablesTag: String { "red.mabu.meinbefund.relate.sendsWearables" + demo }
  private static var firstSendTag: String { "red.mabu.meinbefund.relate.firstSend" + demo }
  private static var personTag: String { "red.mabu.meinbefund.relate.sendsPerson" + demo }
  private static var analysesTag: String { "red.mabu.meinbefund.relate.syncsAnalyses" + demo }

  init() {
    if let data = Keychain.get(Self.linkTag),
      let stored = try? JSONDecoder().decode(LocalRelateLink.self, from: data)
    {
      link = stored
    }
    sendsReports = UserDefaults.standard.bool(forKey: Self.reportsTag)
    sendsWearables = UserDefaults.standard.bool(forKey: Self.wearablesTag)
    sendsPerson = UserDefaults.standard.bool(forKey: Self.personTag)
    syncsAnalyses = UserDefaults.standard.bool(forKey: Self.analysesTag)
  }

  var isPaired: Bool { link != nil }

  // MARK: - Pairing

  /// From a link that arrived from outside the app: held until the person confirms it.
  func offer(_ text: String) {
    notice = nil
    do {
      offered = try LocalRelateLink.parse(text)
    } catch {
      notice = Self.explain(error)
    }
  }

  /// From a scanned or pasted `klarbefund://relate` link, or a confirmed offer.
  func pair(with text: String) async {
    notice = nil
    let candidate: LocalRelateLink
    do {
      candidate = try LocalRelateLink.parse(text)
    } catch {
      notice = Self.explain(error)
      return
    }
    await pair(candidate)
  }

  /// Checks the Mac a link names and keeps the pairing.
  func pair(_ candidate: LocalRelateLink) async {
    notice = nil
    busy = true
    defer { busy = false }
    do {
      let (status, body, sealed) = try await exchange("GET", candidate.statusEndpoint, link: candidate)
      guard status == 200 else { throw ReceiverError(status: status, body: body) }
      let json = (try? JSONSerialization.jsonObject(with: body) as? [String: Any]) ?? [:]
      macObservations = json["observations"] as? Int
      remember(candidate)
      if sealed { learnSeal(candidate) }
      notice = String(localized: "Paired with \(candidate.name). Your values go to \(candidate.store) on that Mac only.")
    } catch let error as URLError where error.code != .cancelled {
      // Not reachable over Wi-Fi (another network, or only a cable between
      // them): the code came from the Mac's own screen, so keep it; sending
      // over the USB cable needs only the token. A wrong certificate
      // (`.cancelled`) is still refused.
      remember(candidate)
      notice = String(localized: "Paired with \(candidate.name), but it cannot be reached over Wi-Fi right now.") + "\n\n" + Self.whatToCheck
    } catch {
      notice = Self.explain(error)
    }
  }

  /// The receiver just answered sealed: from now on this pairing accepts nothing less.
  private func learnSeal(_ used: LocalRelateLink) {
    guard var current = link, current.token == used.token, current.seal != true else { return }
    current.seal = true
    link = current
    if let data = try? JSONEncoder().encode(current) { Keychain.set(data, for: Self.linkTag) }
  }

  private func remember(_ candidate: LocalRelateLink) {
    // Another Mac (another certificate) gets the reports and the weekly means without a further tap
    // (`firstSend`). Year of birth and sex are never part of that: they are decided for each Mac.
    // The same Mac scanned again keeps what the person had switched off.
    if link?.fingerprint != candidate.fingerprint {
      setSendsReports(true)
      setSendsWearables(true)
      setSendsPerson(false)
      setSyncsAnalyses(false)
      UserDefaults.standard.set(true, forKey: Self.firstSendTag)
    }
    link = candidate
    if let data = try? JSONEncoder().encode(candidate) { Keychain.set(data, for: Self.linkTag) }
    // A new Mac starts empty: send everything again.
    UserDefaults.standard.removeObject(forKey: Self.sentTag)
  }

  func forget() {
    stopUSB()
    link = nil
    macObservations = nil
    lastResult = nil
    Keychain.delete(Self.linkTag)
    UserDefaults.standard.removeObject(forKey: Self.sentTag)
    UserDefaults.standard.removeObject(forKey: Self.firstSendTag)
    setSendsReports(false)
    setSendsWearables(false)
    setSyncsAnalyses(false)
  }

  func setSyncsAnalyses(_ on: Bool) {
    syncsAnalyses = on
    if !on { (analysesResult, inStep) = (nil, []) }
    UserDefaults.standard.set(on, forKey: Self.analysesTag)
  }

  func setSendsReports(_ on: Bool) {
    sendsReports = on
    UserDefaults.standard.set(on, forKey: Self.reportsTag)
  }

  func setSendsWearables(_ on: Bool) {
    sendsWearables = on
    UserDefaults.standard.set(on, forKey: Self.wearablesTag)
  }

  func setSendsPerson(_ on: Bool) {
    sendsPerson = on
    UserDefaults.standard.set(on, forKey: Self.personTag)
  }

  /// The year of birth and sex that go with each report, or nothing.
  private var personSent: (year: Int?, sex: RangeSex)? {
    guard sendsPerson else { return nil }
    let year = person.birthDate.map { Calendar(identifier: .gregorian).component(.year, from: $0) }
    return year == nil && person.sex == .any ? nil : (year, person.sex)
  }

  /// One report as the Mac receives it, over Wi-Fi or the cable.
  private func body(_ report: LabReport) -> Data {
    let bundle = LocalGraphExport.bundle(
      fhirJSON: Data(ReportExport.fhirJSON(report).utf8), unmapped: report.extraction.unmapped)
    guard let personSent else { return bundle }
    return LocalGraphExport.withPerson(bundle, birthYear: personSent.year, sex: personSent.sex)
  }

  // MARK: - Export

  /// The first send to a newly paired Mac, without a tap on "Send everything now". It stays due until
  /// every report has arrived: a Mac that could not be reached is tried again when the app comes up.
  /// What the person switches off in the meantime is not sent.
  func firstSend(_ reports: [LabReport]) async {
    guard isPaired, !busy, UserDefaults.standard.bool(forKey: Self.firstSendTag) else { return }
    if sendsReports {
      guard await export(reports) else { return }
    }
    UserDefaults.standard.removeObject(forKey: Self.firstSendTag)
    let sentReports = lastResult
    await exportWearables(reportDates: reports.map(\.effectiveDate))
    if let sentReports, let result = lastResult, result != sentReports {
      lastResult = sentReports + "\n" + result
    }
  }

  /// Sends each report whose values changed since it was last sent to this
  /// Mac; `all` sends every report again (safe: the receiver replaces). True when nothing is left
  /// to send.
  @discardableResult
  func export(_ reports: [LabReport], all: Bool = false) async -> Bool {
    guard let link, sendsReports || all, !fictional else { return false }
    busy = true
    defer { busy = false }
    // One quick look first: off the Mac's Wi-Fi, every report would wait for
    // its own timeout, and the screen stayed busy for minutes.
    if let problem = await problem(link) {
      lastResult = problem
      return false
    }
    var sent = SentRecord.load(Self.sentTag)
    var reportsSent = 0
    var values = 0
    var failed: [String] = []
    // Unlike the EHDS sync, a report with only uncoded values goes too: the
    // Mac is the person's own copy of everything the paper said.
    for report in reports
    where !(report.extraction.coded.isEmpty && report.extraction.unmapped.isEmpty) {
      let key = report.id.uuidString.lowercased()
      // Switching year of birth and sex on (or changing them) sends each
      // report again, so the Mac gets them without a separate request.
      let print = SentRecord.digest(
        LocalGraphExport.fingerprint(
          coded: SentRecord.fingerprint(report), unmapped: report.extraction.unmapped)
          + (personSent.map { "|person:\($0.year ?? 0)-\($0.sex.rawValue)" } ?? ""))
      guard all || sent[key] != print else { continue }
      do {
        let (status, body) = try await request(
          "POST", link.recordEndpoint, link: link,
          body: body(report),
          report: key)
        guard status == 201 else { throw ReceiverError(status: status, body: body) }
        let json = (try? JSONSerialization.jsonObject(with: body) as? [String: Any]) ?? [:]
        values += (json["stored"] as? Int) ?? 0
        sent[key] = print
        reportsSent += 1
        UserDefaults.standard.set(sent, forKey: Self.sentTag)
      } catch {
        failed.append("\(report.title): \(Self.explain(error))")
      }
    }
    var lines: [String] = []
    if reportsSent > 0 || all {
      lines.append(String(localized: "Sent \(values) values from \(reportsSent) reports to \(link.name)."))
    }
    if !failed.isEmpty {
      lines.append(String(localized: "Not sent (\(failed.count)): \(failed.joined(separator: "; "))"))
    }
    if !lines.isEmpty { lastResult = lines.joined(separator: "\n") }
    await refreshStatus()
    return failed.isEmpty
  }

  /// The same weekly means the Trends screen draws, as the EHDS sync sends them.
  func exportWearables(reportDates: [Date], force: Bool = false) async {
    guard let link, sendsWearables || force, !fictional else { return }
    guard await problem(link) == nil else { return }
    busy = true
    defer { busy = false }
    do {
      let period = WearableSeries.period(reportDates: reportDates)
      let series = try await WearableSources.current.series(in: period)
      guard let payload = WearableFHIR.payload(series) else {
        lastResult = String(
          localized: "Apple Health returned no weekly values, so none were sent. What \(link.name) already has stays there.")
        return
      }
      let (status, body) = try await request(
        "POST", link.wearablesEndpoint, link: link, body: payload)
      guard status == 201 else { throw ReceiverError(status: status, body: body) }
      let json = (try? JSONSerialization.jsonObject(with: body) as? [String: Any]) ?? [:]
      lastResult = String(
        localized: "Sent \((json["stored"] as? Int) ?? 0) weekly values from \(series.count) device trends to \(link.name).")
    } catch {
      lastResult = String(localized: "Device trends not sent: \(Self.explain(error))")
    }
    await refreshStatus()
  }

  #if RISK_OVERVIEW
    /// Anamnesis answers and assessments: sends `entries` to the Mac, which stores the ones it lacks and
    /// answers with the ones this phone lacks. Returns those. Nothing is changed or deleted on either side.
    /// `onlyNew`: not when the Mac has all of them since the last exchange.
    func syncAnalyses(_ entries: [HealthEntry], onlyNew: Bool = false) async -> [HealthEntry] {
      guard let link, syncsAnalyses, !fictional, !syncing else { return [] }
      if onlyNew, inStep.isSuperset(of: entries.map(\.id)) { return [] }
      syncing = true
      defer { syncing = false }
      do {
        let (status, body) = try await request("GET", link.statusEndpoint, link: link, timeout: 4)
        guard status == 200 else { throw ReceiverError(status: status, body: body) }
        let about = (try? JSONSerialization.jsonObject(with: body) as? [String: Any]) ?? [:]
        guard (about["analyses"] as? Int ?? 0) >= HealthEntryExchange.version else {
          analysesResult = String(localized: "\(link.name) cannot sync the anamnesis and analyses yet. Update Klarbefund for Mac and try again.")
          return []
        }
        let (answered, reply) = try await request(
          "POST", link.url.appendingPathComponent(HealthEntryExchange.path), link: link,
          body: JSONEncoder().encode(HealthEntryExchange(entries: entries)))
        guard answered == 200 else { throw ReceiverError(status: answered, body: reply) }
        let answer = try JSONDecoder().decode(HealthEntryExchange.self, from: reply)
        // Forgotten, erased or switched off meanwhile: nothing comes in any more.
        guard self.link?.fingerprint == link.fingerprint, syncsAnalyses else { return [] }
        let new = HealthEntry.missing(answer.entries, in: entries).filter { (try? $0.check()) != nil }
        inStep = Set((entries + new).map(\.id))
        let refused = (answer.refused ?? 0) + answer.entries.count - new.count
        let time = Date().formatted(date: .omitted, time: .shortened)
        analysesResult = String(
          localized: "In step with \(link.name) at \(time): \(answer.stored ?? 0) sent, \(new.count) received.")
        if refused > 0 {
          analysesResult! += "\n" + String(localized: "Not taken over: \(refused). One of the two apps does not know these questions yet; update both.")
        }
        return new
      } catch let error as URLError where error.code != .cancelled {
        analysesResult = Self.unreachable(link.name)
      } catch {
        analysesResult = Self.explain(error)
      }
      return []
    }
  #endif

  /// Nil when the receiver answers within a few seconds (over Wi-Fi); otherwise what to tell the person.
  /// A Mac that answers but does not know the code is not "cannot be reached": the code is what to change.
  private func problem(_ link: LocalRelateLink) async -> String? {
    do {
      let (status, body) = try await request("GET", link.statusEndpoint, link: link, timeout: 4)
      if status == 200 { return nil }
      if status == 401 { return Self.explain(ReceiverError(status: status, body: body)) }
    } catch let error as SealedRequest.Failure {
      return Self.explain(error)
    } catch {}
    return Self.unreachable(link.name)
  }

  func refreshStatus() async {
    guard let link, !fictional else { return }
    if let (status, body) = try? await request("GET", link.statusEndpoint, link: link), status == 200,
      let json = try? JSONSerialization.jsonObject(with: body) as? [String: Any]
    {
      macObservations = json["observations"] as? Int
    }
  }

  // MARK: - Send over USB cable

  /// The port the Mac's `health-graph usb` connects to through usbmuxd.
  static let usbPort: UInt16 = 8788

  /// Waits on the phone's loopback (reachable from the Mac only through the
  /// USB cable, never over Wi-Fi) for the paired Mac. The Mac sends the
  /// pairing token first; only then do every report and, if the person sends
  /// them, the Apple Health weekly means go out, as the same bundles Wi-Fi
  /// sends. One Mac, one transfer, then the port closes.
  func startUSB(_ reports: [LabReport]) async {
    usbLog("USB: start (paired: \(link != nil), listening: \(!usbListeners.isEmpty))")
    guard let link, usbListeners.isEmpty, !fictional else { return }
    // Listen at once and gather the data meanwhile: reading a year of Apple
    // Health takes a while on a real phone, and the screen should say
    // "Waiting for the Mac" from the tap on, not look dead.
    let wearables = sendsWearables
    let frames = Task { @MainActor () -> [Data] in
      var frames: [Data] = []
      for report in reports
      where !(report.extraction.coded.isEmpty && report.extraction.unmapped.isEmpty) {
        let bundle = self.body(report)
        let key = report.id.uuidString.lowercased()
        frames.append(Data(#"{"type":"record","report":"\#(key)","bundle":"#.utf8) + bundle + Data("}".utf8))
      }
      if wearables, let series = await Self.weeklySeries(reportDates: reports.map(\.effectiveDate)) {
        frames.append(Data(#"{"type":"wearables","bundle":"#.utf8) + WearableFHIR.json(series) + Data("}".utf8))
      }
      frames.append(Data(#"{"type":"end"}"#.utf8))
      usbLog("USB: \(frames.count) frames ready")
      return frames
    }
    listen(token: link.token, name: link.name, frames: frames)
  }

  /// The weekly means, or nil if HealthKit has none or takes longer than 45 s.
  private static func weeklySeries(reportDates: [Date]) async -> [WearableSeries]? {
    let period = WearableSeries.period(reportDates: reportDates)
    let once = Once()
    return await withCheckedContinuation { (done: CheckedContinuation<[WearableSeries]?, Never>) in
      Task { @MainActor in
        var series: [WearableSeries]?
        do { series = try await WearableSources.current.series(in: period) } catch { series = nil }
        if once.claim() { done.resume(returning: series?.isEmpty == false ? series : nil) }
      }
      Task {
        try? await Task.sleep(for: .seconds(45))
        if once.claim() { done.resume(returning: nil) }
      }
    }
  }

  #if DEBUG
    /// `-MBUSBSelfTest`: listen at launch with a fixed test token and no data,
    /// so `health-graph usb --test-token` can check the cable path on a real
    /// phone without a person's values or a tap.
    static let usbSelfTestToken = "usb-self-test-token-0000000000000000"

    /// Screenshots only (`-MBShot relatePaired|relateUnreachable|relateUSB|relateUSBDone`): a
    /// fictional Mac on a TEST-NET address (RFC 5737, never routed), held in
    /// memory and never stored. Nothing is sent, checked or listened for.
    func showFictionalPairing(_ screen: DemoSeed.Screen) {
      guard DemoSeed.isRequested else { return }
      fictional = true
      link = LocalRelateLink(
        url: URL(string: "https://192.0.2.10:8787")!, token: "fictional-screenshot-token",
        fingerprint: String(repeating: "0", count: 64), name: "Demo-Mac", store: "health.rl")
      macObservations = 52
      sendsReports = true
      switch screen {
      case .relateUnreachable:
        lastResult = Self.unreachable("Demo-Mac")
      case .relateUSB:
        usb = .waiting
      case .relateUSBDone:
        let (stored, sent, weekly, name) = (52, 7, 120, "Demo-Mac")
        usb = .done(String(localized: "Sent \(stored) values from \(sent) reports and \(weekly) weekly values over USB to \(name)."))
      default:
        break
      }
    }
    func startUSBSelfTest() {
      guard ProcessInfo.processInfo.arguments.contains("-MBUSBSelfTest"), usbListeners.isEmpty else { return }
      usbLog("USB self-test: listening")
      listen(token: Self.usbSelfTestToken, name: "self-test", frames: Task { [Data(#"{"type":"end"}"#.utf8)] })
    }
  #endif

  private func listen(token: String, name: String, frames payload: Task<[Data], Never>) {
    // Loopback only, both families: usbmux on the phone may connect over
    // IPv4 or IPv6, and nothing on the Wi-Fi can reach either address.
    guard let port = NWEndpoint.Port(rawValue: Self.usbPort) else { return }
    var failures: [String] = []
    for host in ["127.0.0.1", "::1"] {
      let parameters = NWParameters.tcp
      parameters.requiredLocalEndpoint = .hostPort(host: NWEndpoint.Host(host), port: port)
      parameters.allowLocalEndpointReuse = true
      do {
        let listener = try NWListener(using: parameters)
        listener.newConnectionHandler = { [weak self] connection in
          Task { @MainActor in await self?.serveUSB(connection, token: token, frames: payload, name: name) }
        }
        listener.stateUpdateHandler = { [weak self] state in
          usbLog("USB listener \(host): \(state)")
          guard case .failed(let error) = state else { return }
          Task { @MainActor in self?.listenerFailed(listener, error) }
        }
        listener.start(queue: .main)
        usbListeners.append(listener)
      } catch {
        usbLog("USB listener \(host): \(error)")
        failures.append(error.localizedDescription)
      }
    }
    if usbListeners.isEmpty {
      finishUSB(.failed(failures.joined(separator: "; ")))
    } else {
      usb = .waiting
      usbBackground = UIApplication.shared.beginBackgroundTask(withName: "Send over USB") { [weak self] in
        Task { @MainActor in self?.stopUSB() }
      }
    }
  }

  /// One family failing (a phone without IPv6 loopback, say) is fine while the other listens.
  private func listenerFailed(_ listener: NWListener, _ error: NWError) {
    listener.cancel()
    usbListeners.removeAll { $0 === listener }
    if usbListeners.isEmpty, usb == .waiting { usb = .failed(error.localizedDescription) }
  }

  func stopUSB() {
    usbListeners.forEach { $0.cancel() }
    usbListeners = []
    endUSBBackground()
    if usb == .waiting || usb == .sending { usb = .off }
  }

  private func endUSBBackground() {
    guard usbBackground != .invalid else { return }
    UIApplication.shared.endBackgroundTask(usbBackground)
    usbBackground = .invalid
  }

  private func finishUSB(_ outcome: USBTransfer) {
    usbListeners.forEach { $0.cancel() }
    usbListeners = []
    endUSBBackground()
    usb = outcome
  }

  private func serveUSB(
    _ connection: NWConnection, token: String, frames: Task<[Data], Never>, name: String
  ) async {
    usbLog("USB: connection from \(connection.endpoint)")
    guard usb == .waiting else {  // one Mac, one transfer
      connection.cancel()
      return
    }
    usb = .sending
    let channel = FrameChannel(connection)
    defer { connection.cancel() }
    do {
      try await channel.open()
      let hello = (try? JSONSerialization.jsonObject(with: await channel.read()) as? [String: Any]) ?? [:]
      guard let given = hello["token"] as? String, Self.sameSecret(given, token) else {
        try? await channel.write(Data(#"{"type":"error","error":"not the paired Mac"}"#.utf8))
        finishUSB(.failed(String(localized: "The Mac on the cable is not the paired one, so nothing was sent.")))
        return
      }
      for frame in await frames.value { try await channel.write(frame) }
      let reply = (try? JSONSerialization.jsonObject(with: await channel.read()) as? [String: Any]) ?? [:]
      let stored = reply["stored"] as? Int ?? 0
      let sent = reply["reports"] as? Int ?? 0
      let weekly = reply["weekly"] as? Int ?? 0
      finishUSB(.done(String(localized: "Sent \(stored) values from \(sent) reports and \(weekly) weekly values over USB to \(name).")))
      await refreshStatus()
    } catch {
      finishUSB(.failed(String(localized: "USB transfer failed: \(error.localizedDescription)")))
    }
  }

  /// Compares secrets without leaking where they differ.
  nonisolated static func sameSecret(_ a: String, _ b: String) -> Bool {
    let x = Array(a.utf8)
    let y = Array(b.utf8)
    var diff = UInt8(x.count == y.count ? 0 : 1)
    for i in 0..<max(x.count, y.count) {
      diff |= (i < x.count ? x[i] : 0) ^ (i < y.count ? y[i] : 0)
    }
    return diff == 0
  }

  // MARK: - Transport

  private func request(
    _ method: String, _ url: URL, link: LocalRelateLink, body: Data? = nil,
    report: String = "", timeout: TimeInterval = 20
  ) async throws -> (Int, Data) {
    let (status, data, sealed) = try await exchange(
      method, url, link: link, body: body, report: report, timeout: timeout)
    if sealed { learnSeal(link) }
    return (status, data)
  }

  /// Sealed with the pairing token inside the pinned TLS connection (`SealedRequest`), so neither the
  /// token nor a value depends on the certificate alone.
  private func exchange(
    _ method: String, _ url: URL, link: LocalRelateLink, body: Data? = nil,
    report: String = "", timeout: TimeInterval = 20
  ) async throws -> (status: Int, body: Data, sealed: Bool) {
    let pin = PinnedCertificate(fingerprint: link.fingerprint)
    let session = URLSession(configuration: .ephemeral, delegate: pin, delegateQueue: nil)
    defer { session.finishTasksAndInvalidate() }
    let base = link.url
    return try await SealedRequest.perform(
      method, url.path, token: link.token, required: link.seal == true, report: report, body: body
    ) { method, path, headers, body in
      var request = URLRequest(url: base.appendingPathComponent(path))
      request.httpMethod = method
      request.timeoutInterval = timeout
      if let body {
        request.setValue("application/fhir+json", forHTTPHeaderField: "Content-Type")
        request.httpBody = body
      }
      for (name, value) in headers { request.setValue(value, forHTTPHeaderField: name) }
      let (data, response) = try await session.data(for: request)
      let http = response as? HTTPURLResponse
      var received: [String: String] = [:]
      for (name, value) in http?.allHeaderFields ?? [:] {
        if let name = name as? String, let value = value as? String { received[name.lowercased()] = value }
      }
      return SealedRequest.Reply(status: http?.statusCode ?? 0, headers: received, body: data)
    }
  }

  /// Nothing was sent, and what the person can do about it.
  static func unreachable(_ name: String) -> String {
    String(localized: "\(name) cannot be reached over Wi-Fi right now. Nothing was sent.") + "\n\n" + whatToCheck
  }

  /// The causes a person can fix. iOS reports a missing Local Network permission and an old address
  /// both as "cannot connect", so all of them are listed. No USB cable here: Klarbefund for Mac
  /// receives over Wi-Fi only, and the cable has its own section below.
  private static var whatToCheck: String {
    String(localized: "Please check:\n• Klarbefund is open on the Mac, and both devices are on the same Wi-Fi.\n• On this iPhone, Settings > Privacy & Security > Local Network is on for Klarbefund.\n• The Mac may have a new address: scan the code it shows now.")
  }

  static func explain(_ error: Error) -> String {
    switch error {
    case LocalRelateLink.Problem.notARelateLink:
      return String(localized: "That is not a Relate pairing code. On the Mac, open Klarbefund for Mac and scan the code it shows.")
    case LocalRelateLink.Problem.notHTTPS:
      return String(localized: "The code asks for an unencrypted connection. Klarbefund only sends over HTTPS.")
    case let LocalRelateLink.Problem.notLocal(host):
      return String(localized: "\(host) is not on your own network. Klarbefund only exports to a Mac on your Wi-Fi.")
    case LocalRelateLink.Problem.badFingerprint, LocalRelateLink.Problem.weakToken,
      LocalRelateLink.Problem.missing:
      return String(localized: "The code is incomplete. Show it again on the Mac and scan once more.")
    case SealedRequest.Failure.receiverNotProven:
      return String(localized: "The Mac did not prove that it knows the pairing code, so nothing readable was sent. Update Klarbefund on the Mac and scan the code it shows now.")
    case let e as ReceiverError where e.status == 401:
      return String(localized: "The Mac no longer knows this phone. Scan its code again.")
    case let e as ReceiverError:
      return String(localized: "The Mac answered \(e.status).")
    case let e as URLError where e.code == .cancelled:
      return String(localized: "The Mac's certificate is not the one in the code, so nothing was sent. If you made a new pairing code on the Mac, scan it.")
    case let e as URLError:
      return String(localized: "The Mac cannot be reached (\(e.code.rawValue)). Is the receiver running, and is the phone on the same Wi-Fi?")
    default:
      return error.localizedDescription
    }
  }
}

struct ReceiverError: Error {
  let status: Int
  let body: Data
}

/// Accepts the server only when its leaf certificate has the pinned SHA-256.
final class PinnedCertificate: NSObject, URLSessionDelegate, Sendable {
  let fingerprint: String
  init(fingerprint: String) { self.fingerprint = fingerprint }

  func urlSession(
    _ session: URLSession, didReceive challenge: URLAuthenticationChallenge
  ) async -> (URLSession.AuthChallengeDisposition, URLCredential?) {
    guard challenge.protectionSpace.authenticationMethod == NSURLAuthenticationMethodServerTrust,
      let trust = challenge.protectionSpace.serverTrust,
      let chain = SecTrustCopyCertificateChain(trust) as? [SecCertificate],
      let leaf = chain.first,
      CertificatePin.matches(der: SecCertificateCopyData(leaf) as Data, fingerprint: fingerprint)
    else { return (.cancelAuthenticationChallenge, nil) }
    return (.useCredential, URLCredential(trust: trust))
  }
}

/// Length-prefixed frames (4-byte big-endian length, then JSON) over one
/// accepted connection, as `health-graph usb` speaks them.
final class FrameChannel: @unchecked Sendable {
  private let connection: NWConnection
  private let queue = DispatchQueue(label: "red.mabu.meinbefund.usb")
  static let maxFrame = 10 * 1024 * 1024

  init(_ connection: NWConnection) { self.connection = connection }

  func open() async throws {
    try await withCheckedThrowingContinuation { (done: CheckedContinuation<Void, Error>) in
      connection.stateUpdateHandler = { [connection] state in
        switch state {
        case .ready:
          connection.stateUpdateHandler = nil
          done.resume()
        case .failed(let error), .waiting(let error):
          connection.stateUpdateHandler = nil
          done.resume(throwing: error)
        case .cancelled:
          connection.stateUpdateHandler = nil
          done.resume(throwing: CancellationError())
        default:
          break
        }
      }
      connection.start(queue: queue)
    }
  }

  func write(_ body: Data) async throws {
    var length = UInt32(body.count).bigEndian
    let frame = Data(bytes: &length, count: 4) + body
    try await withCheckedThrowingContinuation { (done: CheckedContinuation<Void, Error>) in
      connection.send(
        content: frame,
        completion: .contentProcessed { error in
          if let error { done.resume(throwing: error) } else { done.resume() }
        })
    }
  }

  func read() async throws -> Data {
    let header = try await exactly(4)
    let length = Int(header.withUnsafeBytes { $0.loadUnaligned(as: UInt32.self).bigEndian })
    guard length > 0, length <= Self.maxFrame else { throw URLError(.cannotParseResponse) }
    return try await exactly(length)
  }

  private func exactly(_ count: Int) async throws -> Data {
    try await withCheckedThrowingContinuation { (done: CheckedContinuation<Data, Error>) in
      connection.receive(minimumIncompleteLength: count, maximumLength: count) { data, _, _, error in
        if let error {
          done.resume(throwing: error)
        } else if let data, data.count == count {
          done.resume(returning: data)
        } else {
          done.resume(throwing: URLError(.networkConnectionLost))
        }
      }
    }
  }
}

/// True for the first caller only: lets two racing tasks resume one continuation.
private final class Once: @unchecked Sendable {
  private let lock = NSLock()
  private var claimed = false
  func claim() -> Bool {
    lock.lock()
    defer { lock.unlock() }
    if claimed { return false }
    claimed = true
    return true
  }
}

/// USB transfer states for the debug console (`devicectl ... --console`):
/// listener states, the connecting address and frame counts, never values.
func usbLog(_ line: @autoclosure () -> String) {
  #if DEBUG
    print(line())
  #endif
}
