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

/// The connection to the EHDS demo hub is a test feature: only a TestFlight build has it.
///
/// Decided when the app is built, never while it runs. A build for the App Store is made without the
/// `EHDS_HUB` condition, so nothing on the phone can switch the connection on: App Review Guideline
/// 2.3.1 allows no hidden or dormant feature. `Scripts/archive-and-upload.sh --testflight` sets it.
enum HubFeature {
  #if EHDS_HUB
    static let isBuiltIn = true
  #else
    static let isBuiltIn = false
  #endif

  /// Off until a tester switches it on, under Analysis provider.
  static let shownKey = "red.mabu.meinbefund.testfeatures.ehds"
}

/// The switch for it, at the end of the settings. Not there at all in an App Store build.
struct HubFeatureSection: View {
  @AppStorage(HubFeature.shownKey) private var shown = false

  var body: some View {
    if HubFeature.isBuiltIn {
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
}
