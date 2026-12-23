# Copyright (c) 2026 Sopra Steria SE and others
#
# This program and the accompanying materials are made available under the
# terms of the Apache License, Version 2.0 which is available at
# https://www.apache.org/licenses/LICENSE-2.0.
#
# SPDX-License-Identifier: Apache-2.0

# App Store metadata for Klarbefund, English base and German.
#
# Every claim here is one the app actually makes good on: no "AI-powered
# insights", no "take control of your health". Apple rejects copy it cannot
# verify, and a medical app that oversells is the one that gets asked for a
# CE mark.
#
# What Klarbefund is, in the listing, in the app (LegalViews.swift) and on the
# PDF for the doctor: the person's own compilation of their values for a short
# appointment, not a medical device. The App Store build has nothing that ranks
# or assesses a health risk (RISK_OVERVIEW in project.yml), so the listing may
# say so. TestFlight builds have the risk overview, so BETA_DESCRIPTION may not.

# The App Store name is reserved per locale across every developer account, so
# a name has to be free in every locale the app lists in. "Klarbefund" was
# free for en-GB and held by someone else for de-DE, which would have left one
# app under two names, the German one being the name most of its users would
# see. "Klarbefund" is free in both, so both listings carry it.
#
# Probe a replacement rather than guessing: there is no availability endpoint,
# but creating an appInfoLocalization with the candidate name returns
# ENTITY_ERROR.ATTRIBUTE.INVALID.DUPLICATE.DIFFERENT_ACCOUNT when it is taken,
# and deleting the row again straight away reserves nothing.
APP_NAME = {
    "en-GB": "Klarbefund",
    "de-DE": "Klarbefund",
}

SUBTITLE = {
    "en-GB": "Read and track lab results",
    "de-DE": "Befunde lesen und verfolgen",
}

PROMO = {
    "en-GB": (
        "Have your lab values together for a short doctor's appointment: scanned "
        "from paper, with their source and history. Not a medical device. "
        "No account needed."
    ),
    "de-DE": (
        "Ihre Laborwerte für das kurze Hausarztgespräch beisammen: vom Papier "
        "gescannt, mit Fundstelle und Verlauf. Kein Medizinprodukt. Ohne Konto."
    ),
}

KEYWORDS = {
    "en-GB": "lab,blood,laboratory,results,LOINC,FHIR,OMOP,scan,offline,privacy,trends,cholesterol",
    "de-DE": "Labor,Blutwerte,Befund,Laborwerte,LOINC,FHIR,OMOP,scannen,offline,Verlauf,Cholesterin",
}

SUPPORT_URL = "https://github.com/ma3u/MinimumViableHealthDataspacev2/issues"
MARKETING_URL = "https://klarbefund.mabu.red/"  # the website for iPhone and Mac, English and German
PRIVACY_URL = "https://ma3u.github.io/MinimumViableHealthDataspacev2/meinbefund/privacy.html"

DESCRIPTION = {
"en-GB": """Klarbefund puts your lab values together for the conversation with your family doctor. An appointment often lasts only a few minutes. With Klarbefund you have your values, where each one comes from and how it has changed at hand.

Klarbefund is not a medical device. It does not diagnose, does not assess your risk and does not recommend treatment.

Point the camera at an A4 result sheet, or import a PDF your laboratory sent you. The app finds the page edges, reads the table, and shows every measurement with its unit, the reference range your laboratory printed, and the page and line it was read from, so you can check any value against the paper in front of you.

WHAT IT DOES

• Scans multi-page lab reports and doctor's letters, and imports PDFs and photographs
• Reads values, units and reference ranges out of the table
• Codes each analyte to LOINC, with UCUM units
• Shows the page and line behind every value, so nothing is unverifiable
• Lists the values it could not match and the lines it could not read, instead of quietly dropping them
• Plots a trend for anything measured more than once, marking which points came from a laboratory's own document and which were read from a photograph
• Explains in a sentence what each measurement is, which is a definition of the test and never a reading of your result
• Quotes published reference ranges with the guideline or study behind them and a link to it, beside the range your own laboratory printed
• Reads a body-composition scale's screen from a photograph, so a measurement from the gym joins the same timeline
• Exports a PDF for your doctor, a FHIR R4 bundle for your electronic patient record, and OMOP CDM tables for research
• Saves an encrypted backup file that only your password opens

APPLE HEALTH

If you allow it, the app reads weekly means from Apple Health to show them beside your lab values: resting heart rate, heart rate variability, steps, weight, exercise minutes, cardio fitness, respiratory rate, blood oxygen, active energy, body fat and sleep. It only reads and never writes to Apple Health.

WHAT STAYS ON YOUR PHONE

The app sends your scanned pages nowhere. They leave the phone only in a file you export or back up yourself. Pages and values are encrypted individually, with a key that is unavailable while the phone is locked and is never restored onto another device. The store is excluded from iCloud Backup.

If you use Klarbefund for Mac, you can pair it by QR code. Your reports and weekly means then go to your own Mac over your own network, with no cloud involved.

WHERE AN EXPLANATION COMES FROM

By default the model on your iPhone answers, so your question never reaches a network at all. If you would rather use a service, you enter your own Azure OpenAI resource or your own Anthropic key. You pick the values, see them listed, and confirm before anything is sent. The app adds neither your name nor your date of birth, and never the scanned image. Your phone talks to your service directly, and neither the key nor the values reach the provider of this app.

WORKS OFFLINE

Scanning, reading, coding, storing and exporting run on the device. Explanations do too on an iPhone with Apple Intelligence. None of it needs an account.

PLEASE NOTE

Klarbefund explains what a measurement is and compares it with the range your laboratory printed and with published ranges. What that means for you is for your doctor to say. Values read from a photograph can be misread and are marked preliminary until you check them against the paper. Reference ranges are shown exactly as your laboratory printed them.

Always consult a doctor before making any decision about your health.""",

"de-DE": """Klarbefund stellt Ihre Laborwerte für das Gespräch in Ihrer Hausarztpraxis zusammen. Ein Termin dauert oft nur wenige Minuten. Mit Klarbefund haben Sie Ihre Werte, ihre Herkunft und ihren Verlauf griffbereit.

Klarbefund ist kein Medizinprodukt. Die App stellt keine Diagnose, bewertet kein Risiko und empfiehlt keine Behandlung.

Halten Sie die Kamera auf ein A4-Befundblatt oder importieren Sie ein PDF, das Ihr Labor Ihnen geschickt hat. Die App erkennt die Seitenränder, liest die Tabelle und zeigt jeden Messwert mit Einheit, dem Referenzbereich, den Ihr Labor gedruckt hat, und der Seite und Zeile, aus der er gelesen wurde. So können Sie jeden Wert mit dem Papier vor Ihnen abgleichen.

WAS DIE APP TUT

• Scannt mehrseitige Laborbefunde und Arztbriefe und importiert PDFs und Fotos
• Liest Werte, Einheiten und Referenzbereiche aus der Tabelle
• Codiert jeden Analyten nach LOINC, mit UCUM-Einheiten
• Zeigt zu jedem Wert Seite und Zeile, damit nichts unüberprüfbar bleibt
• Listet auf, was sie nicht zuordnen und welche Zeilen sie nicht lesen konnte, statt es zu verwerfen
• Zeichnet den Verlauf mehrfach gemessener Werte und kennzeichnet, welche Punkte aus einem Originaldokument des Labors stammen und welche aus einem Foto
• Erklärt in einem Satz, was ein Messwert ist: eine Definition des Tests, nie eine Deutung Ihres Ergebnisses
• Zitiert veröffentlichte Referenzbereiche mit der Leitlinie oder Studie dahinter und einem Link darauf, neben dem Bereich, den Ihr eigenes Labor gedruckt hat
• Liest das Display einer Körperanalysewaage vom Foto, damit eine Messung aus dem Fitnessstudio in denselben Verlauf einfließt
• Exportiert ein PDF für Ihre Ärztin oder Ihren Arzt, ein FHIR-R4-Bundle für Ihre elektronische Patientenakte und OMOP-CDM-Tabellen für die Forschung
• Sichert Ihre Befunde in einer verschlüsselten Datei, die nur Ihr Passwort öffnet

APPLE HEALTH

Wenn Sie es erlauben, liest die App Wochenmittel aus Apple Health, um sie neben Ihren Laborwerten zu zeigen: Ruhepuls, Herzfrequenzvariabilität, Schritte, Gewicht, Trainingsminuten, Cardiofitness, Atemfrequenz, Blutsauerstoff, Aktivitätsenergie, Körperfett und Schlaf. Sie liest nur und schreibt nie in Apple Health.

WAS AUF DEM IPHONE BLEIBT

Die App sendet Ihre gescannten Seiten nirgendwohin. Sie verlassen das iPhone nur in einer Datei, die Sie selbst exportieren oder sichern. Seiten und Werte sind einzeln verschlüsselt, mit einem Schlüssel, der bei gesperrtem iPhone nicht verfügbar ist und nie auf ein anderes Gerät übertragen wird. Der Speicher ist vom iCloud-Backup ausgenommen.

Wenn Sie Klarbefund für Mac nutzen, können Sie es per QR-Code koppeln. Ihre Befunde und Wochenmittel gehen dann über Ihr eigenes Netzwerk an Ihren eigenen Mac, ohne Cloud.

WOHER DIE ERKLÄRUNG KOMMT

Standardmäßig antwortet das Modell auf Ihrem iPhone, Ihre Frage erreicht also gar kein Netz. Wenn Sie lieber einen Dienst nutzen, hinterlegen Sie Ihre eigene Azure-OpenAI-Ressource oder Ihren eigenen Anthropic-Schlüssel. Sie wählen die Werte aus, sehen sie aufgelistet und bestätigen, bevor etwas gesendet wird. Die App fügt weder Namen noch Geburtsdatum hinzu und nie das gescannte Bild. Ihr iPhone spricht direkt mit Ihrem Dienst, und weder der Schlüssel noch die Werte erreichen den Anbieter dieser App.

FUNKTIONIERT OFFLINE

Scannen, Lesen, Codieren, Speichern und Exportieren laufen auf dem Gerät. Das Erklären auch, auf einem iPhone mit Apple Intelligence. Nichts davon braucht ein Konto.

BITTE BEACHTEN

Klarbefund erklärt, was ein Messwert ist, und vergleicht ihn mit dem Bereich, den Ihr Labor gedruckt hat, und mit veröffentlichten Bereichen. Was das für Sie bedeutet, sagt Ihnen Ihre Ärztin oder Ihr Arzt. Aus einem Foto gelesene Werte können falsch erkannt werden und gelten als vorläufig, bis Sie sie mit dem Papier abgleichen. Referenzbereiche werden genau so angezeigt, wie Ihr Labor sie gedruckt hat.

Fragen Sie immer eine Ärztin oder einen Arzt, bevor Sie eine Entscheidung über Ihre Gesundheit treffen."""
}

WHATS_NEW = {
    "en-GB": "First release.",
    "de-DE": "Erste Version.",
}


# ---------------------------------------------------------------------------
# TestFlight
#
# A tester opening TestFlight sees the app's icon, its name, a description and
# "What to Test". The icon comes from the uploaded build, so it is blank until
# one exists. The two texts are their own resources in App Store Connect,
# separate from the App Store listing above, and nothing was writing them.

# Shown on the app's page in TestFlight, above the build list.
BETA_DESCRIPTION = {
    "en-GB": (
        "Klarbefund puts your lab values together for the conversation with "
        "your family doctor. It reads a paper lab report with the camera and "
        "keeps the values, where they come from and how they have changed.\n\n"
        "Reading and storing run on the iPhone. The app sends your scanned "
        "pages nowhere, and pages and values are encrypted individually with a "
        "key that is unavailable while the phone is locked.\n\n"
        "Klarbefund is not a medical device. It does not diagnose or recommend "
        "treatment. Values read from a photograph are marked preliminary until "
        "you check them against the paper."
    ),
    "de-DE": (
        "Klarbefund stellt Ihre Laborwerte für das Gespräch in Ihrer "
        "Hausarztpraxis zusammen. Die App liest einen Laborbefund auf Papier "
        "mit der Kamera und behält die Werte, ihre Herkunft und ihren "
        "Verlauf.\n\n"
        "Lesen und Speichern laufen auf dem iPhone. Die App sendet Ihre "
        "gescannten Seiten nirgendwohin. Seiten und Werte sind einzeln "
        "verschlüsselt, mit einem Schlüssel, der bei gesperrtem Gerät nicht "
        "verfügbar ist.\n\n"
        "Klarbefund ist kein Medizinprodukt. Die App stellt keine Diagnose "
        "und empfiehlt keine Behandlung. Aus einem Foto gelesene Werte gelten "
        "als vorläufig, bis Sie sie mit dem Papier abgleichen."
    ),
}

# Shown beside one build. Rewrite this for each upload: it is what a tester is
# being asked to look at, not a changelog.
WHAT_TO_TEST = {
    "en-GB": (
        "Build 31. New since build 30:\n"
        "- When you pair a new Mac, the iPhone now sends your reports and Apple "
        "Health weekly means at once. You no longer need to tap \"Send "
        "everything now\". If the Mac cannot be reached, the app tries again "
        "the next time you open it.\n"
        "- Your year of birth and sex are still sent only if you switch that "
        "on.\n"
        "- Backup and restore, in the menu: save your reports with their "
        "scanned pages in one file that only your password opens, and bring "
        "them back on this or another iPhone.\n"
        "- The connection to the EHDS demo hub is now a test feature and hidden "
        "at first. Only TestFlight builds have it. If you are connected, "
        "nothing changes. Otherwise switch it on under Analysis provider > "
        "\"Show the EHDS demo hub\".\n"
        "- \"Send my device trends to my EHDS record\" now sends only what it "
        "names: resting heart rate, heart rate variability, steps and body "
        "weight. Earlier builds sent the weekly means of your other Apple "
        "Health readings too.\n\n"
        "Worth trying:\n"
        "1. On the Mac, choose \"New pairing code…\" and scan the code with "
        "the iPhone. Your data should arrive without another tap.\n"
        "2. Switch off Wi-Fi on the iPhone, choose \"New pairing code…\" on the "
        "Mac again and scan it. Switch Wi-Fi back on, leave the app and open it "
        "again: the data should arrive now.\n"
        "3. Switch off \"Send my reports\", then correct a value: nothing "
        "should be sent."
    ),
    "de-DE": (
        "Build 31. Neu seit Build 30:\n"
        "- Wenn Sie einen neuen Mac koppeln, sendet das iPhone Ihre Befunde und "
        "die Wochenmittel aus Apple Health jetzt sofort. \"Jetzt alles senden\" "
        "müssen Sie dafür nicht mehr antippen. Ist der Mac nicht erreichbar, "
        "versucht es die App beim nächsten Öffnen wieder.\n"
        "- Geburtsjahr und Geschlecht werden weiterhin nur gesendet, wenn Sie "
        "das einschalten.\n"
        "- Sichern und wiederherstellen, im Menü: Speichern Sie Ihre Befunde "
        "mit den gescannten Seiten in einer Datei, die nur Ihr Passwort "
        "öffnet, und holen Sie sie auf dieses oder ein anderes iPhone zurück.\n"
        "- Die Verbindung zum EHDS-Demo-Hub ist jetzt eine Testfunktion und "
        "zunächst ausgeblendet. Es gibt sie nur in TestFlight-Builds. Sind Sie "
        "verbunden, ändert sich nichts. Sonst schalten Sie sie unter "
        "Analyse-Anbieter > \"EHDS-Demo-Hub anzeigen\" ein.\n"
        "- \"Meine Geräte-Trends an meine EHDS-Akte senden\" sendet jetzt nur noch, was dort steht: Ruhepuls, "
        "Herzfrequenzvariabilität, Schritte und Körpergewicht. Frühere Builds "
        "haben auch die Wochenmittel Ihrer anderen Apple-Health-Werte "
        "gesendet.\n\n"
        "Lohnt sich:\n"
        "1. Wählen Sie auf dem Mac \"Neuer Code zum Koppeln …\" und scannen Sie den Code mit "
        "dem iPhone. Ihre Daten sollten ohne weiteres Antippen ankommen.\n"
        "2. Schalten Sie am iPhone das WLAN aus, wählen Sie auf dem Mac noch "
        "einmal \"Neuer Code zum Koppeln …\" und scannen Sie ihn. Schalten Sie "
        "das WLAN wieder ein, verlassen Sie die App und öffnen Sie sie erneut: "
        "Jetzt sollten die Daten ankommen.\n"
        "3. Schalten Sie \"Meine Befunde senden\" aus und korrigieren Sie dann einen "
        "Wert: Es sollte nichts gesendet werden."
    ),
}

# ---------------------------------------------------------------------------
# App Review
#
# The notes the reviewer reads, not shown to anyone else, so English only.
# Version 1.0 (15) was turned down on 2026-11-13 under Guideline 2.1,
# "Information Needed": Apple asked six questions and wants the answers in this
# field. The numbers below are Apple's. Every statement was checked against
# the source; check it again for the build that is submitted. That build is made
# without --testflight, so the connection to the EHDS demo hub and the risk
# overview are not in it and are not mentioned here.
REVIEW_NOTES = """Answers to your message of 13 November 2026 (Guideline 2.1).

1. SCREEN RECORDING
Attached to this submission. Recorded on an iPhone 17 Pro. It starts with launching the app. All data shown is invented. The app has no paid content and no user-generated content that others can see.

2. PURPOSE AND AUDIENCE
Klarbefund is a personal compilation of lab values for the conversation with one's family doctor. In Germany such an appointment often lasts only a few minutes, so patients need their values at hand. It is for adults who get lab results on paper or as a PDF. It reads the table, shows each value with its unit, the range the laboratory printed and the line it was read from, plots values measured more than once, and writes a PDF for the doctor. It does not diagnose, assess risk or recommend treatment, and tells users to consult a doctor.

3. HOW TO TRY IT
No login is needed for the main features.
- Sample file (invented data): https://github.com/ma3u/relate-hackathon-team/raw/main/apps/ios/Tests/SharedTests/Fixtures/three-column-practice-sheet.pdf
- Save it to Files, then in the app tap + > Import a PDF or photo. Or print it and use + > Scan report.
- Tap the report to see its values; tap a value for its history and source line.
- Menu (...) > Health graph: the same values as a small database on the iPhone, with counts and the history of each test.
- Menu > Analysis provider: who answers questions. Default: the model on the iPhone, which needs Apple Intelligence.
- Menu > Backup and restore: writes an encrypted file with a password the user chooses. The user decides where to save it. The app does not store it in iCloud: if iCloud Drive is chosen, the app removes the file again and says why.
- Menu > Delete all my data erases everything on the phone.
Optional:
- Apple Health: Trends > Show trends from Apple Health. Read only, after the system permission.
- Menu > Export to my Mac (Relate): needs our Mac app, pairs by QR code on the local network. Pairing sends the reports and weekly means to that Mac at once.

4. EXTERNAL SERVICES
None is needed for the core features: text recognition (Apple Vision), storage and explanations (Apple's on-device model) run on the iPhone. Optional, only if the user sets them up:
- Azure OpenAI with the user's own resource and key
- Anthropic API with the user's own key
- the user's own Mac on the local network
Before values go to an AI service, the app lists them and asks for consent. No analytics, advertising or tracking. No payments.

5. REGIONS
The app has the same features in all regions. It is in English and German. The on-device model depends on Apple Intelligence being available for the device, language and region.

6. REGULATED FIELD AND THIRD-PARTY MATERIAL
Klarbefund is not a medical device and provides no medical service. It shows what the laboratory printed and general definitions of tests. Published reference ranges are cited with a link to the source. Lab codes are LOINC (Regenstrief Institute) and units are UCUM, both used under their free licences, with the notices in the app."""

# Optional, and deliberately not hard-coded: App Store Connect shows this
# address to every tester, and whose address it is, is not a decision for a
# file in a repository. Unset means the field is left alone.
import os as _os

FEEDBACK_EMAIL = _os.environ.get("ASC_FEEDBACK_EMAIL")

# App Store Connect field limits. Exceeding one is a rejected PATCH, so they
# are checked here rather than discovered in an HTTP 409.
LIMITS = {"subtitle": 30, "promotionalText": 170, "keywords": 100,
          "description": 4000, "whatsNew": 4000,
          "betaDescription": 4000, "whatToTest": 4000, "reviewNotes": 4000}

# Which dict each length-limited field comes from, so the limits above can be
# checked without the checker knowing the name of every constant.
FIELD_SOURCE = {
    "subtitle": "SUBTITLE",
    "promotionalText": "PROMO",
    "keywords": "KEYWORDS",
    "description": "DESCRIPTION",
    "whatsNew": "WHATS_NEW",
    "betaDescription": "BETA_DESCRIPTION",
    "whatToTest": "WHAT_TO_TEST",
}


# ── macOS: Klarbefund for Mac (same record, universal purchase) ──────────────
MAC_PROMO = {
    "en-GB": (
        "Your lab reports and Apple Watch data in one health graph on your own Mac, sealed while "
        "the app is closed. Ask Claude about it, read-only."
    ),
    "de-DE": (
        "Ihre Laborbefunde und Apple-Watch-Daten in einem Gesundheitsgraphen auf Ihrem eigenen Mac, "
        "versiegelt, solange die App geschlossen ist. Fragen Sie Claude, nur lesend."
    ),
}

MAC_KEYWORDS = {
    "en-GB": "lab,blood,results,health graph,Neo4j,Relate,Claude,MCP,LOINC,FHIR,privacy,offline",
    "de-DE": "Labor,Blutwerte,Befund,Gesundheit,Graph,Neo4j,Relate,Claude,LOINC,FHIR,Datenschutz",
}

MAC_DESCRIPTION = {
    "en-GB": """Klarbefund for Mac keeps a connected copy of your health data on hardware you own.

Pair it with Klarbefund on your iPhone by scanning a QR code. Your scanned lab reports, every value with its LOINC code and the page and line it came from, and your Apple Health weekly means arrive over your own Wi-Fi, encrypted and pinned to this Mac. No cloud is involved.

On the Mac they become one health graph in Neo4j Relate, an embedded graph database: your reports and values, their codes, official and optimal reference ranges, and the health risks each measure is a marker of, every link with its source.

Your graph stays private:
• One file inside the app's sandbox, sealed with AES-256 while the app is closed. The key stays in this Mac's keychain.
• Nothing is uploaded. The iPhone talks only to the paired Mac.

Ask Claude, with one click:
"Connect Claude Desktop" installs a read-only connector. Then ask, for example, "What is in my health graph?", "Which of my values are outside the guideline range?" or "Prepare my next doctor's visit." Claude reads your graph only while Klarbefund for Mac is open, and only the rows it asks for go into your conversation.

Klarbefund is not a medical device. It helps you understand your data and prepare questions for your doctor; it does not diagnose or advise on treatment.""",
    "de-DE": """Klarbefund für Mac bewahrt eine verknüpfte Kopie Ihrer Gesundheitsdaten auf Ihrem eigenen Gerät auf.

Koppeln Sie es mit Klarbefund auf Ihrem iPhone, indem Sie einen QR-Code scannen. Ihre gescannten Laborbefunde, jeder Wert mit seinem LOINC-Code und der Seite und Zeile, aus der er stammt, und Ihre Apple-Health-Wochenmittel kommen über Ihr eigenes WLAN, verschlüsselt und an diesen Mac gebunden. Keine Cloud ist beteiligt.

Auf dem Mac werden sie zu einem Gesundheitsgraphen in Neo4j Relate, einer eingebetteten Graphdatenbank: Ihre Befunde und Werte, ihre Codes, offizielle und optimale Referenzbereiche und die Gesundheitsrisiken, für die ein Wert ein Marker ist, jede Verbindung mit ihrer Quelle.

Ihr Graph bleibt privat:
• Eine Datei in der Sandbox der App, mit AES-256 versiegelt, solange die App geschlossen ist. Der Schlüssel bleibt im Schlüsselbund dieses Macs.
• Nichts wird hochgeladen. Das iPhone spricht nur mit dem gekoppelten Mac.

Fragen Sie Claude, mit einem Klick:
„Claude Desktop verbinden" installiert einen Konnektor, der nur liest. Fragen Sie dann zum Beispiel „Was ist in meinem Gesundheitsgraphen?", „Welche meiner Werte liegen außerhalb des Leitlinienbereichs?" oder „Bereite meinen nächsten Arzttermin vor." Claude liest Ihren Graphen nur, solange Klarbefund für Mac geöffnet ist, und nur die Zeilen, die es abfragt, gelangen in Ihr Gespräch.

Klarbefund ist kein Medizinprodukt. Es hilft Ihnen, Ihre Daten zu verstehen und Fragen für Ihre Ärztin oder Ihren Arzt vorzubereiten; es stellt keine Diagnose und gibt keine Therapieempfehlung.""",
}
