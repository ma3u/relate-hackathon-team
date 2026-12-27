/*
 * Copyright (c) 2026 Sopra Steria SE and others
 *
 * This program and the accompanying materials are made available under the
 * terms of the Apache License, Version 2.0 which is available at
 * https://www.apache.org/licenses/LICENSE-2.0.
 *
 * SPDX-License-Identifier: Apache-2.0
 */
import XCTest

#if RISK_OVERVIEW
/// The anamnesis, the doctor's letter and the analyses on the iPhone, on demo data only
/// (`-MBDemoSeed`): answers are kept in memory and in the demo's own graph.
final class AnamnesisLetterUITests: XCTestCase {
  override func setUp() {
    continueAfterFailure = false
  }

  /// Opens a screen from the list and switches the demo graph on when it is off.
  private func open(_ row: String, in app: XCUIApplication) {
    AppDriver.require(app.buttons[row], "the row \(row)").tap()
    let on = app.buttons["graph-switch-on"]
    if on.waitForExistence(timeout: 2) { on.tap() }
  }

  private func any(_ id: String, in app: XCUIApplication) -> XCUIElement {
    app.descendants(matching: .any).matching(identifier: id).firstMatch
  }

  /// One answer to a protocol, stored; the letter then exists and can be shared.
  func testAnswersAreStoredAndTheLetterIsBuilt() {
    let app = AppDriver.launch()
    open("home-anamnesis", in: app)
    AppDriver.require(any("anamnesis-values", in: app), "the questions from the values", timeout: 30)
    AppDriver.scrollTo(any("anamnesis-findrisc", in: app), in: app).tap()
    AppDriver.require(any("protocol-status", in: app), "the protocol")
    let answer = app.buttons.matching(NSPredicate(format: "identifier BEGINSWITH 'answer-'")).firstMatch
    AppDriver.scrollTo(answer, in: app).tap()
    let save = AppDriver.require(app.buttons["anamnesis-save"], "the save button")
    XCTAssertTrue(save.isEnabled, "an answer can be saved")
    save.tap()
    let message = AppDriver.require(any("anamnesis-message", in: app), "the result")
    XCTAssertTrue(message.label.hasPrefix("Answers stored on this iPhone"), message.label)
    app.navigationBars.buttons.firstMatch.tap()
    AppDriver.require(app.buttons["graph-screen-done"], "Done").tap()

    open("home-letter", in: app)
    let web = app.webViews.firstMatch
    XCTAssertTrue(web.waitForExistence(timeout: 30), "the letter")
    XCTAssertTrue(web.staticTexts.firstMatch.waitForExistence(timeout: 10), "the letter has text")
    let share = app.buttons["letter-share"]
    XCTAssertTrue(share.isEnabled)
    share.tap()
    XCTAssertTrue(
      app.otherElements["ActivityListView"].waitForExistence(timeout: 15)
        || app.navigationBars["UIActivityContentView"].exists, "the share sheet with the PDF")
  }

  /// What the reports measured is ticked, with the value and its date, instead of being asked.
  func testMeasuredValuesArePrefilled() {
    let app = AppDriver.launch()
    open("home-anamnesis", in: app)
    AppDriver.require(any("anamnesis-values", in: app), "the questions from the values", timeout: 30)
    AppDriver.scrollTo(any("anamnesis-le8", in: app), in: app).tap()
    AppDriver.require(any("protocol-status", in: app), "the protocol")
    let lipids = AppDriver.scrollTo(app.buttons["answer-le8-lipids-160-189"], in: app)
    XCTAssertTrue(lipids.isSelected, "total 212 minus HDL 48 is 164 mg/dL")
    AppDriver.scrollTo(AppDriver.text(containing: "total 212 minus HDL 48 mg/dL", in: app), in: app)
    let shot = XCTAttachment(screenshot: app.screenshot())
    shot.lifetime = .keepAlways
    add(shot)
    XCTAssertTrue(AppDriver.scrollTo(app.buttons["answer-le8-glucose-normal"], in: app).isSelected, "HbA1c 5.4 %")
  }

  /// Without an analysis there is nothing to list, so the row is not offered.
  func testAnalysesAreOfferedOnlyWhenThereAreSome() {
    let app = AppDriver.launch()
    AppDriver.require(app.buttons["home-anamnesis"], "the list")
    XCTAssertFalse(app.buttons["home-analyses"].exists)
  }

  func testAnAnalysisFromTheMacOpens() {
    let app = XCUIApplication()
    app.launchArguments = ["-MBDemoSeed", "-MBDemoAnalysis"]
    app.launch()
    AppDriver.require(app.buttons["home-analyses"], "the analyses row").tap()
    AppDriver.require(any("analysis-row", in: app), "the analysis").tap()
    AppDriver.require(app.staticTexts["LDL above the target"], "its finding")
  }
}
#endif
