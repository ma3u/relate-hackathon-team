/*
 * Copyright (c) 2026 Sopra Steria SE and others
 *
 * This program and the accompanying materials are made available under the
 * terms of the Apache License, Version 2.0 which is available at
 * https://www.apache.org/licenses/LICENSE-2.0.
 *
 * SPDX-License-Identifier: Apache-2.0
 */

#if EHDS_HUB

import Shared
import SwiftUI

/// The connection to the EHDS demo hub is a test feature: only a TestFlight build has it.
///
/// Decided when the app is built, never while it runs: without the `EHDS_HUB` condition none of its
/// code is compiled, so an App Store build does not contain it at all. App Review Guideline 2.5.19
/// allows no hidden or dormant feature, in the binary either. `Scripts/archive-and-upload.sh
/// --testflight` sets the condition, and `Scripts/check-store-build.sh` looks into the finished app.
enum HubFeature {
  /// Off until a tester switches it on, under Analysis provider.
  static let shownKey = "red.mabu.meinbefund.testfeatures.ehds"
}

/// The switch for it, at the end of the settings.
struct HubFeatureSection: View {
  @AppStorage(HubFeature.shownKey) private var shown = false

  var body: some View {
    Section {
      Toggle("Show the EHDS demo hub", isOn: $shown)
        .accessibilityIdentifier("test-feature-ehds")
    } header: {
      Text("Test feature, TestFlight only")
    } footer: {
      Text("Adds My EHDS record to the start screen. While you are connected it stays there, so you can always stop sending or disconnect.")
    }
  }
}

/// "My EHDS record" at the top of the list, once a tester has switched the feature on. Someone with
/// an account or a connection keeps the row whatever the switch says: it is where sending is
/// switched off and the account deleted.
struct HubShortcut: View {
  @ObservedObject var model: AppModel
  @EnvironmentObject private var connection: EHDSConnection
  @AppStorage(HubFeature.shownKey) private var showsHub = false

  var body: some View {
    if showsHub || connection.account != nil || connection.isConnected {
      ShortcutRow(
        title: "My EHDS record", detail: Text(recordDetail),
        systemImage: "link", id: "home-ehds"
      ) { model.showingConnect = true }
    }
  }

  /// Where the record stands, in one line.
  private var recordDetail: String {
    guard let account = connection.account else {
      return String(localized: "Not connected")
    }
    guard connection.isConnected else {
      return String(localized: "Signed out. Open to sign in again.")
    }
    return connection.sendsReportsSince != nil
      ? String(localized: "Connected as \(account.username), sending on")
      : String(localized: "Connected as \(account.username)")
  }
}

/// The phone's connection to the patient's record on the hub (#473): the connection itself, its
/// sheet, the link that opens it, and what is sent while the person has switched sending on.
struct HubConnection: ViewModifier {
  @EnvironmentObject private var lock: AppLock
  @ObservedObject var model: AppModel
  @StateObject private var connection = EHDSConnection()
  @Environment(\.scenePhase) private var scenePhase

  func body(content: Content) -> some View {
    content
      .sheet(isPresented: $model.showingConnect) {
        ConnectView(connection: connection) { model.showingConnect = false }
      }
      // The patient screen's "Open in Klarbefund", and the camera app reading
      // the QR code, both arrive here as a klarbefund://connect link, once
      // the app lock has let it through.
      .onChange(of: lock.opened) { _, link in
        guard let url = link?.url, url.scheme == "klarbefund", url.host == "connect" else { return }
        model.showingConnect = true
        connection.connect(with: url.absoluteString)
      }
      // My values into my record (#473 phase 3): whenever the reports change,
      // and when the person switches sending on, while it is on.
      .onChange(of: model.reports) { _, reports in
        connection.reportsToSync = { reports }
        Task { await connection.sync(reports) }
      }
      .onAppear { connection.reportsToSync = { [model] in model.reports } }
      .onChange(of: connection.sendsReportsSince) { _, since in
        guard since != nil else { return }
        Task { await connection.sync(model.reports) }
      }
      // And each time the app comes up: what waited while the hub slept, or
      // while the session had ended, goes now (RecordCatchUp).
      .task { await connection.catchUp(model.reports) }
      .onChange(of: scenePhase) { _, phase in
        guard phase == .active else { return }
        Task { await connection.catchUp(model.reports) }
      }
      // My device trends into my record (ADR-057): when the person switches
      // sending on, and each time the app comes up while it is on. A series
      // that did not change since the last send is not sent again.
      .onChange(of: connection.sendsWearablesSince) { _, since in
        guard since != nil else { return }
        Task { await connection.syncWearables(reportDates: model.reports.map(\.effectiveDate)) }
      }
      .task { await connection.syncWearables(reportDates: model.reports.map(\.effectiveDate)) }
      .environmentObject(connection)
  }
}

/// "Delete all my data" reaches the hub too, when the app made an account there: the account first,
/// with its record, every value sent to it and its consents, then everything on this phone. When
/// the hub cannot be reached the phone is still cleared, and the account's password is kept so its
/// deletion can be tried again; it says which happened.
extension EHDSConnection {
  var eraseMessage: Text? {
    guard let account, account.createdByApp else { return nil }
    return Text(
      "Every report, every scanned page and your profile will be removed from this phone, along with the key that opens them. Your EHDS account \(account.username) is deleted on the hub as well: your record, every value sent to it and your research consents. This cannot be undone. Export your data first if you want to keep a copy."
    )
  }

  static func eraseNotice(_ outcome: AccountDeletion) -> String? {
    switch outcome {
    case .none:
      return nil
    case .deleted(let username):
      return String(
        localized:
          "Deleted on this phone and on the hub: the account \(username), its record and every value sent to it.")
    case .failed(let username, let reason):
      return String(
        localized:
          "Deleted on this phone. The account \(username) on the hub could not be deleted; its password stays on this phone, so you can delete it under My EHDS record once the hub can be reached. Reason: \(reason)")
    }
  }
}

#endif  // EHDS_HUB
