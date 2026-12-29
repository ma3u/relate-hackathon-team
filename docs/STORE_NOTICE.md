# The notice in every store

What Klarbefund is and what we do not promise, in the same words on the website, in TestFlight, in the App Store texts, in the Microsoft Store and for Android. The full version is in the [imprint](https://klarbefund.mabu.red/imprint.html#notice-en). `tests/test_site.py` compares the wording with [`apps/ios/appstore/texts.py`](../apps/ios/appstore/texts.py) and the website.

**English**

```text
Klarbefund is not a medical device. It does not diagnose, treat, cure or prevent any medical condition. Always consult a doctor before making any decision about your health.

Klarbefund is a demonstration project from the Relate by Neo4j Hackathon. It is free, open source (Apache 2.0) and meant for learning. We give no warranty. As far as the law allows, we accept no liability for lost data, for values read wrongly from a scan or for wrong conclusions drawn from them. Check every value against the paper and keep your original reports.
```

**Deutsch**

```text
Klarbefund ist kein Medizinprodukt. Es stellt keine Diagnose und dient nicht dazu, Krankheiten zu behandeln, zu heilen oder ihnen vorzubeugen. Fragen Sie immer eine Ärztin oder einen Arzt, bevor Sie eine Entscheidung über Ihre Gesundheit treffen.

Klarbefund ist ein Demonstrationsprojekt aus dem Relate by Neo4j Hackathon. Die App ist kostenlos, quelloffen (Apache 2.0) und zum Lernen gedacht. Wir übernehmen keine Gewähr. Soweit das Gesetz es zulässt, haften wir nicht für verlorene Daten, für falsch gelesene Werte aus einem Scan oder für falsche Schlüsse daraus. Gleichen Sie jeden Wert mit dem Papier ab und bewahren Sie Ihre Originalbefunde auf.
```

## Where it goes

| Store | Field | Who |
|---|---|---|
| TestFlight (iPhone and Mac) | Beta App Description, from `BETA_DESCRIPTION` | App Store Connect, TestFlight, Test Information. Not with `push.py --testflight-only`: that also replaces "What to Test" of the newest build, which can be the Mac's, with the iPhone text |
| App Store | Description, from `DESCRIPTION` and `MAC_DESCRIPTION`. Version 1.0 was withdrawn from review on 28 December 2026: the apps stay on TestFlight | `apps/ios/appstore/push.py`, if it is ever submitted again |
| Microsoft Store (testers only) | Description, both languages, at the top. It can be changed without a new package | Partner Center, product `9N03BJV0PRJQ` |
| Firebase App Distribution (Android) | Release notes, under the list of changes | Firebase console |
| Google Play (not planned; Android stays on Firebase) | Full description, both languages, at the top | Play Console |

- **Apple:** [guideline 2.2](https://developer.apple.com/app-store/review/guidelines/) keeps demonstrations out of the App Store and names TestFlight for them. That is why the App Store version was withdrawn.
- **Google Play:** a [health app](https://support.google.com/googleplay/android-developer/answer/12261419) that is no medical device has to say so in its description. The first paragraph does that. The health apps declaration in the Play Console is still needed.
- The notice does not replace the check whether the software is a medical device. That depends on what it does and how it is described, not on a disclaimer.
