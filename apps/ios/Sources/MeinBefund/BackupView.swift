/*
 * Copyright (c) 2026 Sopra Steria SE and others
 *
 * This program and the accompanying materials are made available under the
 * terms of the Apache License, Version 2.0 which is available at
 * https://www.apache.org/licenses/LICENSE-2.0.
 *
 * SPDX-License-Identifier: Apache-2.0
 */

import Shared
import SwiftUI
import UniformTypeIdentifiers

/// Where a backup file is on its way out of the app and into it.
enum BackupPlace {
  private static let prefix = "Klarbefund-Backup-"

  static func temporaryFile() -> URL {
    let day = Date().formatted(.iso8601.year().month().day())
    let file = FileManager.default.temporaryDirectory
      .appendingPathComponent("\(prefix)\(day).\(BackupFile.fileExtension)")
    try? FileManager.default.removeItem(at: file)
    return file
  }

  /// A backup whose saving was cancelled by closing the app.
  static func removeLeftovers() {
    let tmp = FileManager.default.temporaryDirectory
    let files = (try? FileManager.default.contentsOfDirectory(at: tmp, includingPropertiesForKeys: nil)) ?? []
    for file in files where file.lastPathComponent.hasPrefix(prefix) {
      try? FileManager.default.removeItem(at: file)
    }
  }

  /// Copies the picked file in: it may lie on a server or a stick that goes away while it is read.
  static func bringIn(_ picked: URL) throws -> URL {
    let opened = picked.startAccessingSecurityScopedResource()
    defer { if opened { picked.stopAccessingSecurityScopedResource() } }
    // A name of its own: a backup just made may still be waiting beside it.
    let copy = FileManager.default.temporaryDirectory
      .appendingPathComponent("\(prefix)\(UUID().uuidString).\(BackupFile.fileExtension)")
    try FileManager.default.copyItem(at: picked, to: copy)
    return copy
  }

  static func isInICloud(_ file: URL) -> Bool {
    let opened = file.startAccessingSecurityScopedResource()
    defer { if opened { file.stopAccessingSecurityScopedResource() } }
    return FileManager.default.isUbiquitousItem(at: file)
      || file.path.contains("/Mobile Documents/")
  }

  /// App Review Guideline 5.1.3(ii): an app may not store personal health information in iCloud. The
  /// screen says so before; a file saved there all the same is taken back.
  static func takeBack(_ file: URL) -> Bool {
    let opened = file.startAccessingSecurityScopedResource()
    defer { if opened { file.stopAccessingSecurityScopedResource() } }
    var problem: NSError?
    var removed = false
    NSFileCoordinator().coordinate(writingItemAt: file, options: .forDeleting, error: &problem) {
      removed = (try? FileManager.default.removeItem(at: $0)) != nil
    }
    return removed
  }
}

/// Backup and restore: one encrypted file, saved where the person wants it.
struct BackupView: View {
  @ObservedObject var model: AppModel
  let onClose: () -> Void

  @State private var password = ""
  @State private var repeated = ""
  @State private var visible = false
  @State private var file: URL?
  @State private var saving = false
  @State private var sharing = false

  @State private var picking = false
  @State private var picked: URL?
  @State private var restorePassword = ""

  @State private var working: LocalizedStringKey?
  @State private var result: String?
  @State private var failure: String?

  var body: some View {
    NavigationStack {
      Form {
        if let result {
          Section {
            Label(result, systemImage: "checkmark.circle").accessibilityIdentifier("backup-result")
          }
        }
        if let failure {
          Section {
            Label(failure, systemImage: "exclamationmark.triangle")
              .accessibilityIdentifier("backup-failure")
          }
        }
        if !model.reports.isEmpty { backup }
        restore
      }
      .disabled(working != nil)
      .overlay {
        if let working {
          ProgressView(working).padding().background(.regularMaterial, in: .rect(cornerRadius: 12))
        }
      }
      .navigationTitle("Backup and restore")
      .navigationBarTitleDisplayMode(.inline)
      .toolbar {
        ToolbarItem(placement: .confirmationAction) {
          Button("Done", action: onClose).disabled(working != nil)
        }
      }
      .interactiveDismissDisabled(working != nil)
      .fileImporter(isPresented: $picking, allowedContentTypes: [.data]) { choice in
        clear()
        do {
          drop(&picked)
          picked = try BackupPlace.bringIn(choice.get())
        } catch { failure = explain(error) }
      }
      .onDisappear {
        drop(&file)
        drop(&picked)
      }
    }
  }

  // MARK: - Backup

  private var ready: Bool { BackupFile.isLongEnough(password) && password == repeated }

  @ViewBuilder private var backup: some View {
    Section {
      Group {
        if visible {
          TextField("Password", text: $password).font(.body.monospaced())
        } else {
          SecureField("Password", text: $password)
          SecureField("Repeat password", text: $repeated)
        }
      }
      .textContentType(.newPassword)
      .textInputAutocapitalization(.never)
      .autocorrectionDisabled()
      Button("Suggest a password") {
        password = BackupFile.suggestedPassword()
        repeated = password
        visible = true
      }
      .accessibilityIdentifier("backup-suggest")
      Button {
        Task { await makeBackup() }
      } label: {
        Label("Create backup", systemImage: "lock.doc")
          .foregroundStyle(ready ? AnyShapeStyle(.tint) : AnyShapeStyle(.tertiary))
      }
      .disabled(!ready)
      .accessibilityIdentifier("backup-create")
    } header: {
      Text("Create a backup")
    } footer: {
      Text("At least \(BackupFile.minimumPassword) characters. Keep the password somewhere other than the file, for example in your password manager. Without it nobody can open the backup, not even we.")
    }
    .onChange(of: password) { _, new in
      if visible { repeated = new }
      drop(&file)
    }
    if file != nil {
      Section {
        Button {
          saving = true
        } label: {
          Label("Save to Files", systemImage: "folder")
        }
        .accessibilityIdentifier("backup-save")
        .fileMover(isPresented: $saving, file: file) { moved in
          clear()
          switch moved {
          case .success(let place): saved(at: place)
          case .failure(let error): failure = explain(error)
          }
        }
        Button {
          sharing = true
        } label: {
          Label("Send with AirDrop or another app", systemImage: "square.and.arrow.up")
        }
        .accessibilityIdentifier("backup-share")
        .sheet(isPresented: $sharing) {
          if let file {
            ShareSheet(items: [file], excluding: [.saveToFiles]) { sharing = false }
          }
        }
      } header: {
        Text("The backup is ready")
      } footer: {
        Text("Save it outside this iPhone, for example on your computer or a USB stick. Do not choose iCloud Drive: Apple does not allow apps to store health data there, so Klarbefund removes the file again.")
      }
    }
    Section {
      Text("In the backup: your reports with every value and the scanned pages, your profile and your consents. Not in it: Apple Health data, the pairing with your Mac, and passwords or keys for other services.")
        .font(.footnote)
        .foregroundStyle(.secondary)
    }
  }

  private func makeBackup() async {
    clear()
    drop(&file)
    working = "Encrypting…"
    defer { working = nil }
    do {
      let made = try await model.makeBackup(password: password)
      file = made.file
      result = String(localized: "Backup created, reports in it: \(made.reports). Now save it.")
    } catch { failure = explain(error) }
  }

  private func saved(at place: URL) {
    file = nil
    guard BackupPlace.isInICloud(place) else {
      result = String(localized: "Backup saved. Keep the password safe. If the file is on this iPhone, also copy it to another device: it would be lost with the phone.")
      return
    }
    failure =
      BackupPlace.takeBack(place)
      ? String(localized: "Klarbefund removed the backup from iCloud Drive again, because Apple does not allow apps to store health data there. Create it again and choose another place.")
      : String(localized: "The backup is in iCloud Drive. Apple does not allow apps to store health data there. Please delete it in the Files app and choose another place.")
  }

  // MARK: - Restore

  private var restore: some View {
    Section {
      Button {
        picking = true
      } label: {
        Label(picked == nil ? "Choose a backup file" : "Choose another file", systemImage: "doc.badge.plus")
      }
      .accessibilityIdentifier("backup-pick")
      if picked != nil {
        SecureField("Password of the backup", text: $restorePassword)
          .textContentType(.password)
          .textInputAutocapitalization(.never)
          .autocorrectionDisabled()
        Button {
          Task { await restoreBackup() }
        } label: {
          Label("Restore", systemImage: "arrow.counterclockwise")
        }
        .disabled(restorePassword.isEmpty)
        .accessibilityIdentifier("backup-restore")
      }
    } header: {
      Text("Restore a backup")
    } footer: {
      Text("Adds the reports that are missing on this iPhone. Reports that are already here stay as they are, and nothing is deleted.")
    }
  }

  private func restoreBackup() async {
    guard let source = picked else { return }
    clear()
    working = "Restoring…"
    defer { working = nil }
    do {
      let outcome = try await model.restoreBackup(from: source, password: restorePassword)
      restorePassword = ""
      drop(&picked)
      result = String(
        localized: "Reports restored: \(outcome.added). Already on this iPhone: \(outcome.kept).")
    } catch { failure = explain(error) }
  }

  // MARK: - Helpers

  private func clear() {
    result = nil
    failure = nil
  }

  private func drop(_ url: inout URL?) {
    if let url { try? FileManager.default.removeItem(at: url) }
    url = nil
  }

  private func explain(_ error: Error) -> String {
    switch error as? BackupFile.Problem {
    case .notABackup: return String(localized: "This file is not a Klarbefund backup.")
    case .newerVersion:
      return String(localized: "This backup was made with a newer version of Klarbefund. Update the app first.")
    case .wrongPassword: return String(localized: "The password is wrong, or the file is damaged.")
    case .damaged:
      return String(localized: "This backup is damaged or incomplete. Nothing was restored from it.")
    case .passwordTooShort: return String(localized: "The password is too short.")
    case nil: return error.localizedDescription
    }
  }
}

extension UIActivity.ActivityType {
  /// "Save to Files" of the share sheet. There the app does not learn where the file went.
  static let saveToFiles = UIActivity.ActivityType("com.apple.CloudDocsUI.AddToiCloudDrive")
}
