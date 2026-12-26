/*
 * Copyright (c) 2026 Sopra Steria SE and others
 *
 * This program and the accompanying materials are made available under the
 * terms of the Apache License, Version 2.0 which is available at
 * https://www.apache.org/licenses/LICENSE-2.0.
 *
 * SPDX-License-Identifier: Apache-2.0
 */
#if RISK_OVERVIEW

import HealthGraph
import SwiftUI

/// The assessments in the person's graph, newest first: what a reading of the values and answers
/// concluded (Claude on the Mac stores them, after the person confirmed them). Read only.
struct AnalysesView: View {
  let entries: [HealthEntry]

  private var assessments: [HealthEntry] { entries.filter { $0.assessment != nil }.reversed() }

  var body: some View {
    List {
      Section {
        ForEach(assessments) { entry in
          if let a = entry.assessment {
            NavigationLink {
              AnalysisView(assessment: a, day: GraphScreen.day(entry.authored))
            } label: {
              VStack(alignment: .leading, spacing: 2) {
                Text(a.title)
                Text("\(GraphScreen.day(entry.authored)), findings: \(a.findings.count)")
                  .font(.footnote).foregroundStyle(.secondary)
              }
            }
            .accessibilityIdentifier("analysis-row")
          }
        }
      } footer: {
        Text("Stored on your Mac when you confirmed them, for example in a conversation with Claude, and brought here by the sync. They are notes on your values, not a diagnosis.")
      }
    }
    .navigationTitle("Analyses")
    .navigationBarTitleDisplayMode(.inline)
  }
}

private struct AnalysisView: View {
  let assessment: HealthEntry.Assessment
  let day: String

  var body: some View {
    List {
      Section {
        Text(assessment.title).font(.headline)
        if !assessment.summary.isEmpty { Text(assessment.summary) }
        Text(day).font(.footnote).foregroundStyle(.secondary)
      }
      Section("Findings") {
        ForEach(Array(assessment.findings.enumerated()), id: \.offset) { _, f in
          VStack(alignment: .leading, spacing: 4) {
            Label(kind(f.kind), systemImage: symbol(f.severity)).font(.caption).foregroundStyle(.secondary)
            Text(f.title).font(.body.weight(.semibold))
            if !f.text.isEmpty { Text(f.text) }
          }
          .accessibilityElement(children: .combine)
        }
      }
    }
    .navigationTitle(day)
    .navigationBarTitleDisplayMode(.inline)
    .textSelection(.enabled)
  }

  private func symbol(_ severity: String) -> String {
    switch severity {
    case "high": "exclamationmark.triangle"
    case "watch": "eye"
    default: "info.circle"
    }
  }

  private func kind(_ kind: String) -> String {
    switch kind {
    case "risk": String(localized: "Health risk")
    case "treated": String(localized: "Measured under treatment or diet")
    case "data-quality": String(localized: "Check this value on the paper")
    case "discrepancy": String(localized: "Data and answer disagree")
    case "habit": String(localized: "Habit")
    case "ask-doctor": String(localized: "Ask your doctor")
    case "test": String(localized: "A test that could help")
    default: kind
    }
  }
}

#endif  // RISK_OVERVIEW
