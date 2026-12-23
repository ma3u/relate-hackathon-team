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

/// Backup and restore: what the screen asks for and says. The file itself is covered by
/// `BackupFileTests`, and writing and restoring it through the store by the self-test.
final class BackupUITests: XCTestCase {
  override func setUp() {
    continueAfterFailure = false
  }

  func testABackupNeedsAPasswordAndIsThenOfferedForSaving() {
    let app = AppDriver.launch(.backup)
    let create = AppDriver.require(app.buttons["backup-create"], "Create backup")
    XCTAssertFalse(create.isEnabled, "no backup without a password")
    app.buttons["backup-suggest"].tap()
    XCTAssertTrue(create.isEnabled, "a suggested password is enough")
    create.tap()
    AppDriver.scrollTo(app.buttons["backup-save"], in: app)
    AppDriver.scrollTo(app.buttons["backup-share"], in: app)
  }

  func testRestoringIsReachedFromTheMenu() {
    let app = AppDriver.launch()
    AppDriver.require(app.buttons["More"], "the menu").tap()
    AppDriver.require(app.buttons["Backup and restore"], "the entry").tap()
    AppDriver.require(app.navigationBars["Backup and restore"], "the screen")
    AppDriver.scrollTo(app.buttons["backup-pick"], in: app)
    XCTAssertFalse(app.buttons["backup-restore"].exists, "nothing to restore before a file is chosen")
  }
}
