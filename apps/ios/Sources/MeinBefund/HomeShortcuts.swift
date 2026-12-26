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

/// What used to sit in the ⋯ menu but is part of looking at your reports
/// (2026-10-29): how the values moved, where your record on the hub stands,
/// and reports that look like the same one. At the top of the list, so a
/// person sees them rather than having to know to look; the menu keeps only
/// settings and the rights over your data.
struct HomeShortcuts: View {
  @ObservedObject var model: AppModel

  var body: some View {
    Section {
      ShortcutRow(
        title: "Trends", detail: Text("How your values moved over time"),
        systemImage: "chart.xyaxis.line", id: "home-trends"
      ) { model.showingTrends = true }
      #if RISK_OVERVIEW
        GraphShortcuts(model: model)
      #endif
      #if EHDS_HUB
        HubShortcut(model: model)
      #endif
      // Only when there is something to review: the search used to be a menu
      // entry a person had to think of.
      if model.hasDuplicates {
        ShortcutRow(
          title: "Possible duplicates",
          detail: Text("Some reports look like the same one. Review them."),
          systemImage: "doc.on.doc", id: "home-duplicates"
        ) { model.findDuplicates(startingOver: false) }
      }
    }
  }
}

/// One row of the shortcuts: an icon, a title, a line under it, and the
/// disclosure a row that opens something carries.
struct ShortcutRow: View {
  let title: LocalizedStringKey
  let detail: Text
  let systemImage: String
  let id: String
  let action: () -> Void

  var body: some View {
    Button(action: action) {
      HStack(spacing: 12) {
        Image(systemName: systemImage)
          .font(.body)
          .foregroundStyle(.tint)
          .frame(width: 28)
        VStack(alignment: .leading, spacing: 2) {
          Text(title).foregroundStyle(.primary)
          detail.font(.footnote).foregroundStyle(.secondary)
        }
        Spacer(minLength: 0)
        Image(systemName: "chevron.right")
          .font(.footnote.weight(.semibold))
          .foregroundStyle(.tertiary)
      }
      .contentShape(Rectangle())
    }
    .buttonStyle(.plain)
    .accessibilityIdentifier(id)
  }
}
