/*
 * Copyright (c) 2026 Sopra Steria SE and others
 *
 * This program and the accompanying materials are made available under the
 * terms of the Apache License, Version 2.0 which is available at
 * https://www.apache.org/licenses/LICENSE-2.0.
 *
 * SPDX-License-Identifier: Apache-2.0
 */

#if !EHDS_HUB && !RISK_OVERVIEW

import XCTest

/// What an App Store build must not show, and what it must say. Compiled only in that variant:
///
///   MB_TEST_FEATURES= MB_HOSTED_SERVICE= Scripts/run-ui-tests.sh
///
/// The tests of the EHDS demo hub and of the 3D risk overview are compiled only where those exist.
final class StoreBuildUITests: XCTestCase {
  override func setUp() {
    continueAfterFailure = false
  }

  func testNoHubOnTheStartScreenOrInTheSettings() {
    // The switch a TestFlight tester may have left on changes nothing here.
    var app = AppDriver.launch()
    AppDriver.require(app.buttons["home-trends"], "the list")
    XCTAssertFalse(app.buttons["home-ehds"].exists)
    app = AppDriver.launch(.settings)
    AppDriver.require(app.navigationBars["Analysis provider"], "the settings")
    app.swipeUp()
    XCTAssertFalse(app.switches["test-feature-ehds"].exists)
    XCTAssertFalse(AppDriver.visibleText(app).contains("EHDS"))
  }

  func testTheHealthGraphRanksNoRisks() {
    let app = AppDriver.launch(.graph)
    AppDriver.require(app.switches["graph-enabled"], "the graph switch")
    AppDriver.require(
      app.descendants(matching: .any).matching(identifier: "graph-reports").firstMatch,
      "the report count", timeout: 20)
    XCTAssertFalse(app.descendants(matching: .any).matching(identifier: "graph-3d").firstMatch.exists)
    XCTAssertFalse(AppDriver.visibleText(app).lowercased().contains("risk"))
  }

  func testItSaysWhatItIsFor() {
    let app = AppDriver.launch(.privacy)
    let purpose = AppDriver.require(app.staticTexts["legal-purpose"], "the purpose")
    XCTAssertTrue(purpose.label.contains("your family doctor"), purpose.label)
    XCTAssertTrue(purpose.label.contains("not a medical device"), purpose.label)
  }

  func testTheMacExportNamesNoBeta() {
    let app = AppDriver.launch(.relate)
    AppDriver.require(app.navigationBars.firstMatch, "the Mac export")
    XCTAssertFalse(AppDriver.visibleText(app).contains("TestFlight"))
  }
}

#endif
