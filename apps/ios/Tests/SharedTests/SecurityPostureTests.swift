/*
 * Copyright (c) 2026 Sopra Steria SE and others
 *
 * This program and the accompanying materials are made available under the
 * terms of the Apache License, Version 2.0 which is available at
 * https://www.apache.org/licenses/LICENSE-2.0.
 *
 * SPDX-License-Identifier: Apache-2.0
 */

import Foundation
import Testing

@testable import Shared

/// The security posture the self-assessment claims, pinned as tests
/// (docs/klarbefund/self-assessment.md in the hub repository, BSI TR-03161 part 1). Each test reads
/// the build files the claim points at, so a change that weakens the posture
/// fails here before it ships, instead of surfacing in the next audit.
///
/// The files are read by path from this test file, as the FHIR parity test
/// does with its fixtures, because the package has no resource bundle for them.
@Suite("Security posture: what the self-assessment claims, checked in the build files")
struct SecurityPostureTests {

  private var root: URL {
    URL(fileURLWithPath: #filePath)
      .deletingLastPathComponent()  // SharedTests
      .deletingLastPathComponent()  // Tests
      .deletingLastPathComponent()  // apps/ios
  }

  private func text(_ relative: String) throws -> String {
    try String(contentsOf: root.appendingPathComponent(relative), encoding: .utf8)
  }

  private func plist(_ relative: String) throws -> [String: Any] {
    let data = try Data(contentsOf: root.appendingPathComponent(relative))
    let any = try PropertyListSerialization.propertyList(from: data, format: nil)
    return try #require(any as? [String: Any], "\(relative) is a dictionary plist")
  }

  // O.TrdP: the third-party software is Relate, through this repository's
  // HealthGraph, and the 3D view's library; `Scripts/generate_sbom.py` lists both.
  @Test("The only external Swift package is Relate, held to one minor version")
  func externalPackages() throws {
    let manifest = try text("Package.swift")
    #expect(!manifest.contains(".package("), "the app's own package has no dependency")
    let project = try text("project.yml")
    let start = try #require(project.range(of: "\npackages:\n"))
    let end = try #require(project.range(of: "\ntargets:", range: start.upperBound..<project.endIndex))
    let declared = project[start.upperBound..<end.lowerBound].split(separator: "\n")
      .map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty && !$0.hasPrefix("#") }
    #expect(declared == ["HealthGraph:", "path: ../.."], "project.yml: only this repository's own package")
    let healthGraph = try text("../../Package.swift")
    #expect(healthGraph.components(separatedBy: ".package(").count == 2, "HealthGraph has one dependency")
    #expect(
      healthGraph.contains(
        ".package(url: \"https://github.com/relatedb/relate\", .upToNextMinor(from:"))
  }

  // O.Purp: no tracking, and the privacy manifest says what is collected.
  @Test("Privacy manifest: tracking off, no tracking domains, health data declared")
  func privacyManifest() throws {
    let manifest = try plist("Sources/MeinBefund/PrivacyInfo.xcprivacy")
    #expect(manifest["NSPrivacyTracking"] as? Bool == false)
    #expect((manifest["NSPrivacyTrackingDomains"] as? [Any])?.isEmpty ?? true)
    let types = try #require(manifest["NSPrivacyCollectedDataTypes"] as? [[String: Any]])
    let names = types.compactMap { $0["NSPrivacyCollectedDataType"] as? String }
    #expect(names.contains("NSPrivacyCollectedDataTypeHealth"))
    for type in types {
      // The same answer as the App Privacy label in App Store Connect: health data are personal data.
      #expect(type["NSPrivacyCollectedDataTypeLinked"] as? Bool == true, "the label in App Store Connect says linked")
      #expect(type["NSPrivacyCollectedDataTypeTracking"] as? Bool == false, "no collected type is used for tracking")
    }
  }

  // O.Data: complete file protection is the default for everything the app writes.
  @Test("Entitlements: default data protection is NSFileProtectionComplete")
  func dataProtectionEntitlement() throws {
    let entitlements = try plist("Sources/MeinBefund/MeinBefund.entitlements")
    #expect(entitlements["com.apple.developer.default-data-protection"] as? String == "NSFileProtectionComplete")
  }

  // O.Ntwk: App Transport Security stays on; the only exception is local networking.
  @Test("ATS: no arbitrary loads, no per-domain exception, local networking only")
  func appTransportSecurity() throws {
    let project = try text("project.yml")
    #expect(project.contains("NSAppTransportSecurity:"))
    #expect(project.contains("NSAllowsLocalNetworking: true"))
    #expect(!project.contains("NSAllowsArbitraryLoads"), "ATS must not be switched off")
    #expect(!project.contains("NSExceptionDomains"), "no domain may opt out of ATS")
  }

  // O.Cryp: Apple CryptoKit only, a 256-bit key, Keychain bound to this device while unlocked.
  @Test("Store: AES-GCM under a 256-bit Keychain key, this device only")
  func storeCryptography() throws {
    let store = try text("Sources/MeinBefund/ReportStore.swift")
    #expect(store.contains("SymmetricKey(size: .bits256)"))
    #expect(store.contains("AES.GCM.seal("))
    #expect(store.contains("kSecAttrAccessibleWhenUnlockedThisDeviceOnly"))
    #expect(store.contains("isExcludedFromBackup = true"), "the store stays out of iCloud and iTunes backups")
    #expect(store.contains(".completeFileProtection"))
  }

  // O.Auth: PKCE with S256 for the hub sign-in, tokens never in UserDefaults.
  @Test("Hub sign-in: PKCE S256 in the system web session; tokens in the Keychain")
  func hubSignIn() throws {
    let oidc = try text("Sources/MeinBefund/OIDCSession.swift")
    #expect(oidc.contains("code_challenge_method"))
    #expect(oidc.contains("\"S256\""))
    #expect(oidc.contains("ASWebAuthenticationSession"))
    let connection = try text("Sources/MeinBefund/EHDSConnection.swift")
    #expect(!connection.contains("UserDefaults.standard.set(token"), "no token in UserDefaults")
  }

  // Guideline 2.5.19: nothing hidden or dormant, in the binary either. The hub and the risk overview
  // are compiled only for TestFlight, the operator's service only where someone asks for it.
  @Test("The hub, the risk overview and the hosted service are not compiled into an App Store build")
  func testFeaturesOnlyInTestFlight() throws {
    let project = try text("project.yml")
    #expect(project.contains("\n    MB_TEST_FEATURES: \"\"\n"))
    #expect(project.contains("\n    MB_HOSTED_SERVICE: \"\"\n"))
    #expect(
      project.contains(
        "    Release:\n      SWIFT_ACTIVE_COMPILATION_CONDITIONS: $(MB_TEST_FEATURES) $(MB_HOSTED_SERVICE)\n"))
    #expect(project.contains("    MB_EXCLUDED_: graph3d.html 3d-force-graph.min.js\n"))
    #expect(!(try text("Sources/MeinBefund/MeinBefund.entitlements")).contains("appattest"))
    let gated: [(String, [String])] = [
      ("EHDS_HUB", [
        "MeinBefund/EHDSConnection", "MeinBefund/ConnectView", "MeinBefund/BonusProgrammesView",
        "MeinBefund/HubFeature", "Shared/EHDSAccount", "Shared/EHDSConnect", "Shared/BonusProgrammes",
        "Shared/RecordCatchUp",
      ]),
      ("RISK_OVERVIEW", ["MeinBefund/Graph3DPhoneView"]),
      ("HOSTED_SERVICE", ["MeinBefund/CloudClient", "MeinBefund/OIDCSession"]),
    ]
    for (condition, files) in gated {
      for file in files {
        let source = try text("Sources/\(file).swift")
        let code = source.components(separatedBy: "*/\n").dropFirst().joined(separator: "*/\n")
        #expect(code.hasPrefix("\n#if \(condition)\n"), "\(file)")
        #expect(code.hasSuffix("\n#endif  // \(condition)\n"), "\(file)")
      }
    }
  }

  // O.Plat: HealthKit is read-only.
  @Test("HealthKit: nothing is written back")
  func healthKitReadOnly() throws {
    let source = try text("Sources/MeinBefund/WearableSource.swift")
    #expect(source.contains("requestAuthorization(toShare: []"))
  }

  // Minimisation: a cloud question carries at most this many values and no identity.
  @Test("Cloud question: at most 40 values")
  func cloudQuestionCap() throws {
    let cloud = try text("Sources/Shared/CloudAnalysis.swift")
    #expect(cloud.contains("maxValues = 40"))
  }

  // O.Auth: Face ID, Touch ID or the passcode in front of the results, on by default (ADR-060).
  @Test("App lock: on by default, device-owner authentication, Face ID usage string present")
  func appLock() throws {
    #expect(AppLockPolicy().enabled, "the lock is on unless the person switches it off")
    let lock = try text("Sources/MeinBefund/AppLock.swift")
    #expect(lock.contains(".deviceOwnerAuthentication"), "biometrics with the passcode as the system fallback")
    let project = try text("project.yml")
    #expect(project.contains("INFOPLIST_KEY_NSFaceIDUsageDescription"))
    let german = try text("Sources/MeinBefund/de.lproj/InfoPlist.strings")
    #expect(german.contains("NSFaceIDUsageDescription"))
  }

  // EU AI Act Art. 50: every model answer says which model answered, on device as well as hosted.
  @Test("Every explanation names its provider and model")
  func aiAnswersAreLabelled() throws {
    let onDevice = try text("Sources/MeinBefund/OnDeviceAnalysis.swift")
    #expect(onDevice.contains("provider: \"on-device\""))
    #expect(onDevice.contains("Apple on-device model"))
    let sheet = try text("Sources/MeinBefund/CloudConsentSheet.swift")
    #expect(sheet.contains("Answered by \\(reply.provider), model \\(reply.model)"))
  }

  // Export compliance: the app uses only Apple's cryptography.
  @Test("Export compliance: ITSAppUsesNonExemptEncryption is false")
  func exportCompliance() throws {
    let project = try text("project.yml")
    #expect(project.contains("ITSAppUsesNonExemptEncryption: false"))
  }
}
