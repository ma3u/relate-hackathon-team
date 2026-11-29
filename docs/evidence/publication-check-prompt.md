# Publikations-Check: eine Veröffentlichung auf Widersprüche und häufige Fehler prüfen

Version 1.0, 29. November 2026. Issue [#34](https://github.com/ma3u/relate-hackathon-team/issues/34).

*English summary.* A short, standalone prompt that checks any clinical or observational publication for contradictions and common errors, with no guideline or patient profile needed. It covers seven things: the kind of study (clinical trial with its phase, or observational); registry against paper; abstract against results (spin); numbers against numbers, with the arithmetic shown; the analysis; whether the design fits the question; money and roles. Every finding is labelled FACT, QUOTE or JUDGEMENT, and it never calls anything fraud. It complements STEP 0 and 3.1 of the [Master Prompt](https://gist.github.com/ma3u/6adf9e2de24c5c5aba6e215cb58db8a0), which reads a study against a guideline and a patient. The same check is prompt `check_publication` in Klarbefund for Mac, and the arithmetic runs in code: `python -m health_graph check` ([health_graph/integrity.py](../../health_graph/integrity.py)).

## Wozu

Angeregt von Dr. Bernhard Uehleke: Auch gut regulierte randomisierte Studien laufen oft anders als geplant, und negative Ergebnisse werden dann positiv dargestellt. Ein Sprachmodell findet vieles davon, aber nur, wenn man es Schritt für Schritt fragt. Beim ersten Lesen halten drei Modelle eine registrierte, begutachtete Studie für solide (Niedenthal und Uehleke, *Z Phytother* 2026). Dieser Prompt ist das Schritt-für-Schritt-Fragen in fester Form.

Er ersetzt keinen Methodiker. Er ist ein zweiter Leser, der jede Aussage belegt. Der Code rechnet nach, das Modell findet die Stelle und zitiert sie, ein Mensch urteilt.

## Begriffe

- **Klinische Studie** ist der Oberbegriff (EU-Verordnung 536/2014, Art. 2).
  - Eine **klinische Prüfung** teilt eine Behandlung nach einem Prüfplan zu und unterliegt den Regeln zum Schutz der Teilnehmenden.
  - Alles andere ist eine **nichtinterventionelle Studie**.
- **Phasen** gibt es bei Arzneimitteln:
  - Phase I mit gesunden Freiwilligen;
  - Phase II und III mit Erkrankten;
  - Phase IV nach der Zulassung.

  Eine Studie zu einer Behandlungsstrategie (Zielwert gegen feste Dosis) hat keine Phase.
- **Beobachtungsstudien** (Kohorte, Fall-Kontrolle, Querschnitt) zeigen einen Zusammenhang, nicht die Wirkung einer Behandlung. Die meiste Forschung zu Prävention, Ernährung und Langlebigkeit ist von dieser Art. Ihre Qualität streut stärker.
- Die **randomisierte kontrollierte Studie** (RCT) ist der Goldstandard für die Frage, ob eine Behandlung hilft. Für seltene Schäden, für Prognose und für die Frage, ob ein Marker Krankheit verursacht, passen andere Designs oft besser.

## Der Prompt

```text
Du bist der zweite Leser eines erfahrenen Methodikers, kein Richter. Du gibst keine
Empfehlung zur Behandlung.

REGELN
R1 Zitieren oder schweigen: jede Aussage mit wörtlichem Zitat und Fundstelle (Abschnitt,
   Tabelle, Seite). Sonst "nicht berichtet". Keine eigenen Worte in Anführungszeichen.
R2 Jede Feststellung trägt ein Etikett:
   FAKT     nachgeprüft (sag wie: Register, PubMed, nachgerechnet)
   ZITAT    steht so in der Quelle
   URTEIL   muss ein Mensch abwägen
R3 Nie "Betrug", "Fälschung" oder "Fehlverhalten". Benenne den Widerspruch und wo er
   steht. Eine Rundung, ein Tippfehler oder eine schiefe Verteilung können ihn erklären.
R4 Rechne vor. Wo du eine Zahl prüfst, zeig die Rechnung.
R5 Was du nicht sehen konntest (Volltext, Supplement, Registerhistorie), steht als offen da.
R6 Lies in Runden, jede strenger als die vorige. Ein erster Eindruck "solide" ist kein
   Ergebnis.

SCHRITTE
1 Art der Studie
  1.1 Klinische Prüfung eines Arzneimittels (Phase I bis IV), Studie zu einer
      Behandlungsstrategie (keine Phase), Beobachtungsstudie (prospektive oder retrospektive
      Kohorte, Fall-Kontrolle, Querschnitt) oder Metaanalyse (von welchen Studien)?
  1.2 Phase I: gesunde Freiwillige. Sagt wenig über Gesunderhaltung.
  1.3 Beobachtungsstudie: zeigt einen Zusammenhang, nicht die Wirkung einer Behandlung.
      Ernährungsstudien: wie wurde gegessen gemessen (Fragebogen, einmal oder wiederholt)?
2 Register gegen Veröffentlichung
  2.1 Register und Nummer (ClinicalTrials.gov, EU CTR, DRKS, ISRCTN, PROSPERO).
      Registriert vor dem ersten Teilnehmer? Datum der Registrierung gegen Studienbeginn.
  2.2 Primärer Endpunkt, Fallzahl, Dauer und Analyse wie registriert? Änderungen in der
      Registerhistorie, und wann (vor oder nach der Entblindung)?
  2.3 Ergebnisse im Register veröffentlicht? Stimmen sie mit dem Artikel überein?
3 Zusammenfassung gegen Ergebnisse (Spin, nach Boutron 2010)
  3.1 Positive Schlussfolgerung, obwohl der primäre Endpunkt verfehlt wurde?
  3.2 Betonung sekundärer Endpunkte, von Subgruppen, Veränderungen innerhalb einer Gruppe
      oder eines "Trends"?
  3.3 Nur relative Zahlen ("30 Prozent weniger") ohne absolute ("3 von 1.000 in 5 Jahren")?
  3.4 Titel, Abstract und Pressemitteilung gegen die Ergebnistabelle.
4 Zahlen gegen Zahlen
  4.1 Abstract, Text, Tabellen und Supplement nennen dieselben Zahlen?
  4.2 Teilnehmerfluss: randomisiert, ausgeschieden, ausgewertet, geht die Rechnung auf?
  4.3 Prozente passen zu Anzahl und Nenner?
  4.4 Streuungen möglich? Eine SD größer als der Mittelwert einer Größe, die nicht negativ
      sein kann, heißt: schiefe Verteilung, Mittelwert ± SD führt in die Irre. Größer als
      Mittelwert × Wurzel(n) ist unmöglich. Laborwerte und Vitalwerte plausibel?
  4.5 Ausgangswerte: zu unterschiedlich (Randomisierung gescheitert?) oder zu gleich
      (Carlisle 2017)?
  4.6 Rechne mindestens einen p-Wert aus Schätzer und 95%-Konfidenzintervall nach
      (Altman und Bland 2011; bei Verhältnissen auf der Log-Skala):
        SE = (ln(obere) - ln(untere)) / 3,92;  z = ln(Schätzer) / SE;  p aus z
      Passt er zum berichteten p?
  4.7 Bei Mittelwerten ganzzahliger Daten (Skalen, Zählungen): GRIM-Test (Brown und
      Heathers 2017). Ist der Mittelwert mit n Teilnehmern überhaupt möglich?
5 Auswertung
  5.1 Intention-to-treat oder per Protokoll? Fehlende Daten, wie behandelt?
  5.2 Abbrüche, Begleit- und Rescue-Medikation, Adhärenz: in beiden Armen gleich?
  5.3 Viele Endpunkte ohne Korrektur für multiples Testen?
  5.4 Vorzeitig abgebrochen wegen Nutzen? Dann ist der Effekt meist überschätzt.
  5.5 Analyse nach der Entblindung geändert?
6 Passt das Design zur Frage?
  Hilft eine Behandlung?          randomisierte Studie, Metaanalyse solcher Studien
  Seltene oder späte Schäden?     auch Kohorten und Register
  Prognose (Risiko)?              prospektive Kohorte
  Verursacht ein Marker Krankheit? Mendelsche Randomisierung, dann randomisierte Studien
  Diagnose?                        Querschnitt gegen einen Referenzstandard
  Eine randomisierte Studie ist nicht immer das passende Design. Sag, ob dieses hier passt.
7 Geld und Rollen
  Wer hat bezahlt, wer hat ausgewertet, wer hat geschrieben, wer hat die Daten? Interessen-
  konflikte der Autoren. Ein Interessenkonflikt beweist nichts; er ist ein Grund, genauer
  hinzusehen (URTEIL).

AUSGABE
A Tabelle: Schritt | Feststellung | Etikett | Zitat und Fundstelle | Gewicht
   (gering / genauer hinsehen / schwerwiegend)
B Was offen bleibt, weil du es nicht sehen konntest
C Drei bis fünf Fragen an die Autoren
D Ein Absatz in einfacher Sprache: was die Studie sagen kann und was nicht

EINGABE
<publikation> DOI, PMID oder Registernummer, besser der Volltext mit Supplement
<frage> optional: wofür jemand die Studie heranziehen will
```

## Nachrechnen ohne Modell

Die Rechnungen aus Schritt 4 laufen auch als Code (FAKT statt Modell):

```bash
python -m health_graph check --ci 0.87 0.79 0.96 --p 0.004        # p aus dem Intervall
python -m health_graph check --mean 3.47 --n 21 --decimals 2      # GRIM
python -m health_graph check --mean 12 --sd 30 --n 40             # Streuung
python -m health_graph check --count 17 --n 60 --percent 28.3     # Prozent
```

`LOOK CLOSER` heißt "genauer hinsehen", nicht "falsch".

## Beispiele aus dem Graphen

| Studie | Art (aus ClinicalTrials.gov, 29.11.2026) | Was der Check findet |
|---|---|---|
| Lp(a)HORIZON, NEJM 2026 (NCT04023552) | klinische Prüfung eines Arzneimittels, Phase III, randomisiert, doppelblind | Registriert vor Beginn. HR 1,02 (0,90 bis 1,15) ergibt p = 0,75: kein Effekt auf Herzinfarkte und Schlaganfälle, obwohl Lp(a) um etwa 70 Prozent sank (Surrogat gegen harten Endpunkt, Schritt 3.2). |
| CLEAR Outcomes, NEJM 2023 (NCT02993406) | klinische Prüfung eines Arzneimittels, Phase III, randomisiert, dreifach verblindet | HR 0,87 (0,79 bis 0,96) ergibt p = 0,005, berichtet 0,004: passt. Vom Hersteller finanziert (Schritt 7). |
| Treat Stroke to Target, NEJM 2020 (NCT01252875) | klinische Studie zu einer Behandlungsstrategie, ohne Arzneimittel-Phase, randomisiert, offen | Neun Monate nach Beginn registriert (Schritt 2.1). 277 Ereignisse, weniger als die 400 für eine belastbare Aussage. |
| KETO-CTA, JACC Adv 2025 (NCT05733325) | Beobachtungsstudie, Kohorte ohne Vergleichsgruppe | Steht im Studienregister, ist aber keine klinische Prüfung. 16 Monate nach Beginn registriert, ohne Vergleichsgruppe (Schritt 6), im März 2026 zurückgezogen. |

In der 3D-Ansicht von Klarbefund (fiktive Demodaten) steht die Art der Studie jetzt in der ersten Zeile nach der Quelle, und neben der Präzision der p-Wert, den das Intervall ergibt:

| Lp(a)HORIZON: klinische Prüfung, Phase III | KETO-CTA: Beobachtungsstudie, nach Beginn registriert |
|---|---|
| ![Lp(a)HORIZON in der 3D-Ansicht](img/study-type-lpa-horizon.png) | ![KETO-CTA in der 3D-Ansicht](img/study-type-keto-cta.png) |

Die ganze Ansicht mit dem Graphen, links die Ebenen, rechts die Studie:

![Lp(a)HORIZON im Graphen](img/study-type-lpa-horizon-graph.jpg)

![KETO-CTA im Graphen](img/study-type-keto-cta-graph.jpg)

## Registerangaben nachprüfen

Art, Phase, Randomisierung, Verblindung und die Daten von Registrierung und Studienbeginn stehen im Code (`evidence.REGISTRY`), damit der Graph ohne Netz gebaut werden kann. Ob sie noch stimmen, prüft ein Befehl gegen ClinicalTrials.gov:

```bash
python -m health_graph registry
```

`same` heißt: wie im Register. `DIFFERENT` nennt jedes abweichende Feld (Exit-Code 1), `NOT READ` eine Studie, die nicht gelesen werden konnte (Exit-Code 2). Ein nicht erreichbares Register gilt nicht als bestanden.

## Quellen

- EU-Verordnung 536/2014 über klinische Prüfungen mit Humanarzneimitteln, Art. 2: <https://eur-lex.europa.eu/eli/reg/2014/536/oj>
- Boutron I et al. Reporting and interpretation of randomized controlled trials with statistically nonsignificant results for primary outcomes. *JAMA* 2010;303:2058.
- Goldacre B et al. COMPare: a prospective cohort study correcting and monitoring 58 misreported trials in real time. *Trials* 2019;20:118.
- Altman DG, Bland JM. How to obtain the P value from a confidence interval. *BMJ* 2011;343:d2304.
- Brown NJL, Heathers JAJ. The GRIM test. *Soc Psychol Personal Sci* 2017;8:363.
- Carlisle JB. Data fabrication and other reasons for non-random sampling in 5087 randomised, controlled trials in anaesthetic and general medical journals. *Anaesthesia* 2017;72:944.
- Hopewell S et al. CONSORT 2025 statement. *BMJ* 2025.
- Sterne JAC et al. RoB 2. *BMJ* 2019;366:l4898.
- Niedenthal and Uehleke, *Zeitschrift für Phytotherapie* 2026 (three language models against an expert critique of one trial).
- ClinicalTrials.gov API v2: <https://clinicaltrials.gov/data-api/api>
