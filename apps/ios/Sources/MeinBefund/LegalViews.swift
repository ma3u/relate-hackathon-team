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

/// The privacy summary and the medical disclaimer, in the app.
///
/// App Review 5.1.1(i) requires a privacy policy both in App Store Connect and
/// inside the app, and 1.4.1 requires a medical app to remind people to consult
/// a doctor. Both are here rather than only on a web page, because a link is
/// not a disclosure if the person never opens it.
///
/// The wording is deliberately concrete. "We take your privacy seriously" tells
/// a reader nothing; "the photographs leave this device only in a file you
/// export" is a claim that can be checked, and is the one worth making.
struct PrivacySummary: View {
  let onClose: () -> Void

  var body: some View {
    NavigationStack {
      ScrollView {
        VStack(alignment: .leading, spacing: 18) {
          // The intended purpose, first: a compilation for a short appointment, no medical device.
          Group {
            Label("What Klarbefund is for", systemImage: "list.clipboard")
              .font(.headline)
            Text(
              """
              Klarbefund puts your lab values together for the conversation \
              with your family doctor. An appointment often lasts only a few \
              minutes, so it helps to have the values, where they come from \
              and how they have changed at hand.

              Klarbefund is not a medical device. It does not diagnose and \
              does not recommend treatment. What your values mean is for your \
              doctor to say.
              """)
              .accessibilityIdentifier("legal-purpose")
          }

          Divider()

          Group {
            Text("Your reports stay on this phone")
              .font(.headline)
            Text(
              """
              The photographs are not sent anywhere by the app; they leave \
              this device only in a file you export or back up yourself. They \
              are kept as a PDF next to the values read from them, so a \
              reading can be checked against the original, and both are \
              encrypted individually, with a key that is unavailable while \
              the phone is locked and is never restored onto another device. \
              The store is excluded from iCloud Backup.
              """)
          }

          Group {
            Text("Nothing is sent unless you send it")
              .font(.headline)
            Text(
              """
              When you ask for an explanation you choose the values, see them \
              listed, and confirm. Only those values and your question travel. \
              The app adds nothing about you: not your name, your date of \
              birth or your insurance number. The scanned page they may be \
              printed on is not sent either.

              If you pair your own Mac, your reports and Apple Health weekly \
              means go to that Mac over your own network, without the scanned \
              pages. Your year of birth and sex go there only if you switch \
              that on.
              """)
            #if RISK_OVERVIEW
              Text("If you also switch on the sync of your anamnesis and analyses, your answers go to that Mac, and the answers and analyses stored there come to this phone.")
            #endif
          }

          Group {
            Text("Diagnostics you can export")
              .font(.headline)
            Text(
              """
              To improve how reports are read, you can export a diagnostics \
              archive from the menu. It contains your scanned pages, every \
              value and the recognised text, unencrypted, and goes only where \
              you send it. Nothing is exported unless you choose to.
              """)
          }

          if BringYourOwnProvider.hostedIsConfigured {
            hostedServiceNotes
          } else {
            Group {
              Text("Where the explanation comes from")
                .font(.headline)
              Text(
                """
                By default the model on this iPhone answers, so your question \
                never reaches a network at all. You may instead choose your own \
                Azure resource or Anthropic key, in which case your phone talks \
                to your service directly and neither your key nor your values \
                reach the app provider at all. Whichever is in use is named on \
                the screen before you send.

                What your own provider does with the values, for example \
                whether it stores them or uses them for training, follows from \
                your contract with it.
                """)
            }
          }

          Divider()

          Group {
            Label("This app does not diagnose", systemImage: "stethoscope")
              .font(.headline)
            Text(
              """
              Klarbefund explains what a measurement is and compares it with \
              the range your laboratory printed and with published ranges. \
              What that means for you is for your doctor to say. \
              Values read from a photograph can be misread and are marked \
              preliminary until you check them against the paper. Reference \
              ranges are shown exactly as your laboratory printed them.

              Always consult a doctor before making any decision about your \
              health.
              """)
          }

          Divider()

          // The LOINC and UCUM licenses ask for their notice wherever the
          // content ships; every coded value in this app carries both. Kept
          // verbatim (not localised): it is the licensors' wording.
          Group {
            Label("Codes and units", systemImage: "text.book.closed")
              .font(.headline)
            Text(
              verbatim:
                "This material contains content from LOINC (http://loinc.org). LOINC is copyright © Regenstrief Institute, Inc. and the Logical Observation Identifiers Names and Codes (LOINC) Committee and is available at no cost under the license at http://loinc.org/license. LOINC® is a registered United States trademark of Regenstrief Institute, Inc."
            )
            .font(.footnote)
            .accessibilityIdentifier("legal-loinc")
            Text(
              verbatim:
                "Units follow UCUM. UCUM is copyright © 1999-2024 Regenstrief Institute, Inc. All rights reserved. Used under the UCUM License, Version 1.1 (https://unitsofmeasure.org/license), provided \"AS IS\", without warranties or conditions of any kind."
            )
            .font(.footnote)
            .accessibilityIdentifier("legal-ucum")
            Link("LOINC license", destination: URL(string: "https://loinc.org/license/")!)
              .font(.footnote)
            Link("UCUM license", destination: URL(string: "https://unitsofmeasure.org/license")!)
              .font(.footnote)
          }

          Link(
            "Full privacy policy",
            destination: URL(
              string:
                "https://ma3u.github.io/MinimumViableHealthDataspacev2/meinbefund/privacy.html")!
          )
          .font(.footnote)
        }
        .padding()
      }
      .navigationTitle("Privacy and safety")
      .navigationBarTitleDisplayMode(.inline)
      .toolbar {
        ToolbarItem(placement: .confirmationAction) { Button("Done", action: onClose) }
      }
    }
  }

  /// The Klarbefund service is described only where the build has it
  /// (`HOSTED_SERVICE`); TestFlight and App Store builds do not.
  @ViewBuilder private var hostedServiceNotes: some View {
    #if HOSTED_SERVICE
        Group {
          Text("Where the explanation comes from")
            .font(.headline)
          Text(
            """
            By default the model on this iPhone answers, so your question \
            never reaches a network at all. You may instead choose the \
            Klarbefund service, which processes in the EU, or your own Azure \
            resource or Anthropic key, in which case your phone talks to \
            your service directly and neither your key nor your values reach \
            the app provider at all. Whichever is in use is named on the \
            screen before you send.

            What your own provider does with the values, for example \
            whether it stores them or uses them for training, follows from \
            your contract with it.
            """)
        }

        Group {
          Text("Why signing in is sometimes asked for")
            .font(.headline)
          Text(
            """
            Only the default service asks you to sign in, and only so the \
            limit of 20 explanations a day can be counted per person. The \
            counter stores a one-way hash and a number, not your name. With \
            your own provider there is no sign-in and no limit.
            """)
        }
    #endif
  }
}

/// The one-line reminder, shown where a result is read rather than buried in a
/// settings screen.
///
/// Guideline 1.4.1 asks that apps remind users to check with a doctor before
/// making medical decisions. The moment that matters is when someone is looking
/// at their own numbers, so it goes there.
struct DoctorReminder: View {
  var body: some View {
    HStack(alignment: .firstTextBaseline, spacing: 6) {
      Image(systemName: "stethoscope")
      Text(
        "Not a diagnosis. Values read from a photo may be misread. Talk to your doctor before acting on them."
      )
    }
    .font(.caption)
    .foregroundStyle(.secondary)
  }
}
