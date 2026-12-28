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

# What Klarbefund is and what we do not promise, word for word the same in every
# store and on the website (docs/STORE_NOTICE.md; tests/test_site.py compares them).
# Apple's guideline 2.2 keeps demonstrations out of the App Store, so with this
# text the listing there may be refused. TestFlight is the place for one.
NOTICE = {
    "en-GB": (
        "Klarbefund is a demonstration project from the Relate by Neo4j "
        "Hackathon. It is free, open source (Apache 2.0) and meant for "
        "learning. We give no warranty. As far as the law allows, we accept "
        "no liability for lost data, for values read wrongly from a scan or "
        "for wrong conclusions drawn from them. Check every value against "
        "the paper and keep your original reports."
    ),
    "de-DE": (
        "Klarbefund ist ein Demonstrationsprojekt aus dem Relate by Neo4j "
        "Hackathon. Die App ist kostenlos, quelloffen (Apache 2.0) und zum "
        "Lernen gedacht. Wir übernehmen keine Gewähr. Soweit das Gesetz es "
        "zulässt, haften wir nicht für verlorene Daten, für falsch gelesene "
        "Werte aus einem Scan oder für falsche Schlüsse daraus. Gleichen "
        "Sie jeden Wert mit dem Papier ab und bewahren Sie Ihre "
        "Originalbefunde auf."
    ),
}

DESCRIPTION = {
"en-GB": f"""Klarbefund puts your lab values together for the conversation with your family doctor. An appointment often lasts only a few minutes.

Klarbefund is not a medical device. It does not diagnose, does not assess your risk and does not recommend treatment.

{NOTICE["en-GB"]}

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

PLEASE NOTE

Klarbefund explains what a measurement is and compares it with the range your laboratory printed and with published ranges. What that means for you is for your doctor to say. Values read from a photograph are marked preliminary until you check them.

Always consult a doctor before making any decision about your health.""",

"de-DE": f"""Klarbefund stellt Ihre Laborwerte für das Gespräch in Ihrer Hausarztpraxis zusammen. Ein Termin dauert oft nur wenige Minuten.

Klarbefund ist kein Medizinprodukt. Die App stellt keine Diagnose, bewertet kein Risiko und empfiehlt keine Behandlung.

{NOTICE["de-DE"]}

Halten Sie die Kamera auf ein A4-Befundblatt oder importieren Sie ein PDF Ihres Labors. Die App erkennt die Seitenränder, liest die Tabelle und zeigt jeden Messwert mit Einheit, dem Referenzbereich, den Ihr Labor gedruckt hat, und der Seite und Zeile, aus der er gelesen wurde. So können Sie jeden Wert mit dem Papier vor Ihnen abgleichen.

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

BITTE BEACHTEN

Klarbefund erklärt, was ein Messwert ist, und vergleicht ihn mit dem Bereich, den Ihr Labor gedruckt hat, und mit veröffentlichten Bereichen. Was das für Sie bedeutet, sagt Ihnen Ihre Ärztin oder Ihr Arzt. Aus einem Foto gelesene Werte gelten als vorläufig, bis Sie sie abgleichen.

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
        "you check them against the paper.\n\n"
        + NOTICE["en-GB"]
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
        "als vorläufig, bis Sie sie mit dem Papier abgleichen.\n\n"
        + NOTICE["de-DE"]
    ),
}

# Shown beside one build. Rewrite this for each upload: it is what a tester is
# being asked to look at, not a changelog.
WHAT_TO_TEST = {
    "en-GB": (
        "Build 37. New since build 35:\n"
        "- \"Anamnesis\": questions your values leave open, and validated "
        "questionnaires.\n"
        "- \"Doctor's letter\": your values, their history and your answers "
        "on A4 pages, for your GP or a specialist, to share as a PDF or "
        "print.\n"
        "- \"Analyses\": what earlier readings of your values concluded, "
        "brought over from your Mac.\n"
        "- \"Sync anamnesis and analyses\", under Export to my Mac: in both "
        "directions, off until you switch it on. It needs Klarbefund for "
        "Mac build 29 or later.\n"
        "- More results are found on pages with many values. The app now "
        "also reads each page in two halves, so a page can take slightly "
        "longer.\n"
        "- When a printed reference range could not be read, the app looks "
        "at that spot again. If that does not help, the row is listed with "
        "the lines that could not be read.\n"
        "- When Apple Health returns no values, the weekly values your Mac or "
        "your EHDS record already has are no longer deleted.\n\n"
        "Worth trying:\n"
        "1. Open \"Anamnesis\" and answer one questionnaire. Then open "
        "\"Doctor's letter\" and check that your answers are in it.\n"
        "2. Switch on the sync on your iPhone while Klarbefund is open on "
        "your Mac. Answers from each side should appear on the other.\n"
        "3. Scan a report with many values on one page and compare every "
        "line with the paper, including the reference ranges.\n"
        "4. Open an older report that has missing values and choose \"Read "
        "again with this version\" in its menu. Values you have checked "
        "yourself are kept."
    ),
    "de-DE": (
        "Build 37. Neu seit Build 35:\n"
        "- \"Anamnese\": Fragen, die Ihre Werte offenlassen, und validierte "
        "Fragebögen.\n"
        "- \"Arztbrief\": Ihre Werte, deren Verlauf und Ihre Antworten auf "
        "A4-Seiten, für die Hausarzt- oder Facharztpraxis, als PDF zum "
        "Teilen oder zum Drucken.\n"
        "- \"Analysen\": was frühere Auswertungen Ihrer Werte ergeben haben, "
        "von Ihrem Mac übernommen.\n"
        "- \"Anamnese und Analysen abgleichen\", unter An meinen Mac "
        "exportieren: in beide Richtungen, ausgeschaltet, bis Sie es "
        "einschalten. Dafür brauchen Sie Klarbefund für Mac ab Build 29.\n"
        "- Auf Seiten mit vielen Werten werden mehr Ergebnisse gefunden. "
        "Die App liest jede Seite jetzt zusätzlich in zwei Hälften, deshalb"
        " kann eine Seite etwas länger dauern.\n"
        "- Konnte ein gedruckter Referenzbereich nicht gelesen werden, "
        "schaut sich die App die Stelle noch einmal an. Hilft das nicht, "
        "steht die Zeile bei den nicht gelesenen Zeilen.\n"
        "- Liefert Apple Health keine Werte, werden die Wochenwerte, die schon "
        "auf Ihrem Mac oder in Ihrer EHDS-Akte stehen, nicht mehr gelöscht.\n\n"
        "Lohnt sich:\n"
        "1. \"Anamnese\" öffnen und einen Fragebogen beantworten. Danach "
        "\"Arztbrief\" öffnen und prüfen, ob Ihre Antworten darin stehen.\n"
        "2. Den Abgleich auf dem iPhone einschalten, während Klarbefund auf"
        " Ihrem Mac geöffnet ist. Die Antworten jeder Seite sollten auf der"
        " anderen erscheinen.\n"
        "3. Einen Befund mit vielen Werten auf einer Seite scannen und jede"
        " Zeile mit dem Papier vergleichen, auch die Referenzbereiche.\n"
        "4. Einen älteren Befund öffnen, in dem Werte fehlen, und in seinem"
        " Menü \"Mit dieser Version neu auswerten\" wählen. Werte, die Sie "
        "selbst geprüft haben, bleiben erhalten."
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
Attached to this submission. Recorded on an iPhone 17 Pro. It starts with launching the app. The recording shows a separate test copy of build 34 without Apple Health access and with the app lock turned off. The App Store build asks for Face ID or the passcode at launch. All data shown is invented. The app has no paid content and no user-generated content that others can see.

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
# Unlike the App Store build for the iPhone, the Mac app has the 3D view with the
# ranked health risks and the published risk scores (the owner's decision of
# 2026-12-24). So this text says so, and "does not assess your risk" may not
# appear here. No "<" either: App Store Connect takes it for HTML and refuses the text.
MAC_PROMO = {
    "en-GB": (
        "Your lab values and Apple Health trends in one health graph on your own Mac: "
        "in 3D, as a letter for your doctor, or as questions to an AI you choose."
    ),
    "de-DE": (
        "Ihre Laborwerte und Apple-Health-Trends in einem Graphen auf Ihrem Mac: "
        "in 3D, als Brief für die Arztpraxis oder als Fragen an eine KI Ihrer Wahl."
    ),
}

MAC_KEYWORDS = {
    "en-GB": "lab,blood,results,health graph,Neo4j,Relate,Claude,MCP,LOINC,FHIR,privacy,offline",
    "de-DE": "Labor,Blutwerte,Befund,Gesundheit,Graph,Neo4j,Relate,Claude,LOINC,FHIR,Datenschutz",
}

MAC_DESCRIPTION = {
    "en-GB": f"""Klarbefund for Mac keeps a connected copy of your lab values on your own Mac and helps you prepare for a short doctor's appointment.

It needs Klarbefund on your iPhone. Scan the QR code the Mac shows, and your iPhone sends your scanned lab reports and Apple Health weekly means over your own network, encrypted and only to this Mac. No cloud is involved.

WHAT IT DOES

• Keeps your reports and values in one health graph, each with its LOINC code and the page and line it came from
• Compares values with published guideline ranges and the range your laboratory printed, and names the source
• Shows the graph in 3D: your values, the studies behind them and six health risks, ordered by which of your recent values lie outside a range
• Asks questionnaires from published sources, for example about diet, activity and family history, and keeps your answers in your graph
• Writes a letter for your GP or a specialist, short or full, in English or German, to save as a PDF or print
• Says when a value printed only as a limit, such as "less than 5", cannot be judged

ASK AN AI, IF YOU LIKE

Klarbefund can connect Claude, ChatGPT, Gemini or a local model on your Mac to your graph. You set this up yourself. The AI can look things up while Klarbefund is open. It cannot change your values. The rows it asks for go into your conversation, and with Claude, ChatGPT and Gemini that means to their provider. With a local model they stay on your Mac. It can also save your answers and its findings from a conversation in your graph, and is told to ask you first.

The ready-made questions also ask the AI to calculate published risk scores such as SCORE2. An AI can miscalculate or misread your values.

WHAT STAYS ON YOUR MAC

The graph is one file inside the app's sandbox. It is sealed with AES-256 when you quit Klarbefund, lock the screen or let the Mac sleep. The key stays in this Mac's keychain. Klarbefund itself uploads nothing and needs no account.

PLEASE NOTE

Klarbefund is not a medical device. It does not diagnose and does not recommend treatment. The order of the health risks sorts your values by published ranges and is not a finding about you: a value outside a range does not mean you are ill, and one inside does not rule it out. Values read from a photograph can be misread.

{NOTICE["en-GB"]}

Always consult a doctor before making any decision about your health.""",
    "de-DE": f"""Klarbefund für Mac bewahrt eine verknüpfte Kopie Ihrer Laborwerte auf Ihrem eigenen Mac auf und hilft Ihnen, einen kurzen Arzttermin vorzubereiten.

Sie brauchen dazu Klarbefund auf Ihrem iPhone. Scannen Sie den QR-Code, den der Mac zeigt. Ihr iPhone sendet dann Ihre gescannten Laborbefunde und die Wochenmittel aus Apple Health über Ihr eigenes Netzwerk, verschlüsselt und nur an diesen Mac. Keine Cloud ist beteiligt.

WAS DIE APP TUT

• Bewahrt Ihre Befunde und Werte in einem Gesundheitsgraphen auf, jeden Wert mit LOINC-Code und der Seite und Zeile, aus der er stammt
• Vergleicht Werte mit veröffentlichten Leitlinienbereichen und dem Bereich, den Ihr Labor gedruckt hat, und nennt die Quelle
• Zeigt den Graphen in 3D: Ihre Werte, die Studien dahinter und sechs Gesundheitsrisiken, geordnet danach, welche Ihrer neueren Werte außerhalb eines Bereichs liegen
• Stellt Fragebögen aus veröffentlichten Quellen, zum Beispiel zu Ernährung, Bewegung und Familiengeschichte, und bewahrt Ihre Antworten in Ihrem Graphen auf
• Schreibt einen Brief für Ihre Hausarzt- oder Facharztpraxis, kurz oder ausführlich, auf Deutsch oder Englisch, zum Sichern als PDF oder zum Drucken
• Sagt, wenn ein nur als Grenze gedruckter Wert wie „kleiner als 5“ nicht beurteilbar ist

EINE KI FRAGEN, WENN SIE MÖCHTEN

Klarbefund kann Claude, ChatGPT, Gemini oder ein lokales Modell auf Ihrem Mac mit Ihrem Graphen verbinden. Das richten Sie selbst ein. Die KI kann nachschlagen, solange Klarbefund geöffnet ist. Ihre Werte kann sie nicht ändern. Die Zeilen, die sie abfragt, gelangen in Ihr Gespräch, bei Claude, ChatGPT und Gemini also zu deren Anbieter. Bei einem lokalen Modell bleiben sie auf Ihrem Mac. Sie kann auch Ihre Antworten und ihre Ergebnisse aus einem Gespräch in Ihrem Graphen sichern und ist angewiesen, Sie vorher zu fragen.

Die fertigen Fragen lassen die KI auch veröffentlichte Risiko-Scores wie SCORE2 berechnen. Eine KI kann sich verrechnen oder Ihre Werte falsch lesen.

WAS AUF IHREM MAC BLEIBT

Der Graph ist eine Datei in der Sandbox der App. Er wird mit AES-256 versiegelt, wenn Sie Klarbefund beenden, den Bildschirm sperren oder der Mac in den Ruhezustand geht. Der Schlüssel bleibt im Schlüsselbund dieses Macs. Klarbefund selbst lädt nichts hoch und braucht kein Konto.

BITTE BEACHTEN

Klarbefund ist kein Medizinprodukt. Die App stellt keine Diagnose und empfiehlt keine Behandlung. Die Reihenfolge der Gesundheitsrisiken sortiert Ihre Werte nach veröffentlichten Bereichen und ist kein Befund über Sie: Ein Wert außerhalb eines Bereichs heißt nicht, dass Sie krank sind, und ein Wert innerhalb schließt es nicht aus. Aus einem Foto gelesene Werte können falsch erkannt werden.

{NOTICE["de-DE"]}

Fragen Sie immer eine Ärztin oder einen Arzt, bevor Sie eine Entscheidung über Ihre Gesundheit treffen.""",
}
