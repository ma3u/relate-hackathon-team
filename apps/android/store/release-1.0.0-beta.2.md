# Klarbefund for Android 1.0.0-beta.2 (versionCode 3)

Firebase App Distribution has `1.0.0-beta.1` (versionCode 2). This build targets Android 16 (API level 36), as Google Play requires for new apps.

## Release notes

Both texts fit Google Play's limit of 500 characters, and can be used for Firebase as they are.

**English (en-GB)**

```text
• Safer transfer: your phone encrypts every report with the secret from the pairing code, on top of the encrypted connection. The secret itself is no longer sent. The app on your computer must be up to date.
• Klarbefund shows whether the connection uses the new quantum-safe standard (ML-KEM), and which side is missing it.
• Ready for Android 16.

After the update, please make a new pairing code on your computer once and scan it.
```

**Deutsch (de-DE)**

```text
• Sicherere Übertragung: Ihr Handy verschlüsselt jeden Befund zusätzlich mit dem Geheimnis aus dem Kopplungscode. Das Geheimnis selbst wird nicht mehr gesendet. Die App auf dem Computer muss aktuell sein.
• Klarbefund zeigt, ob die Verbindung den neuen quantensicheren Standard (ML-KEM) nutzt und welcher Seite er fehlt.
• Bereit für Android 16.

Bitte erstellen Sie nach dem Update am Computer einmal einen neuen Kopplungscode und scannen Sie ihn.
```

Under the list, add the text from [`docs/STORE_NOTICE.md`](../../../docs/STORE_NOTICE.md) in Firebase. On Google Play it goes at the top of the full description instead, because the release notes have no room for it.

## Sign the package

CI builds the package but has no signing key. Whoever holds the beta key takes the artifact `klarbefund-android-release-unsigned` of the last [android run on `main`](https://github.com/ma3u/relate-hackathon-team/actions/workflows/android.yml?query=branch%3Amain), or builds it as in the [README](../README.md#signing-beta-releases-for-firebase-app-distribution).

**Firebase (APK).** It must be the key of `1.0.0-beta.1`: Android refuses the update with any other key, and uninstalling the app would delete the health graph on the phone. `apksigner` asks for the password:

```bash
apksigner sign --ks klarbefund-beta-release.jks --ks-key-alias klarbefund-beta --out klarbefund-1.0.0-beta.2.apk app-release-unsigned.apk
```

```bash
apksigner verify --print-certs klarbefund-1.0.0-beta.2.apk
```

**Google Play (App Bundle).** Sign with the upload key; Google signs what it delivers. An app from Google Play then has another key than the Firebase beta, so testers cannot update from one to the other. They have to send their data to the computer first, uninstall the beta and install from Google Play.

```bash
jarsigner -keystore klarbefund-upload.jks -signedjar klarbefund-1.0.0-beta.2.aab app-release.aab klarbefund-upload
```

## Before Google Play

These are open in [issue #83](https://github.com/ma3u/relate-hackathon-team/issues/83):

- the Play Console account, and whether the 14-day test with 12 testers applies
- the [privacy policy](https://klarbefund.mabu.red/privacy.html), which does not describe the Android app yet
- the forms for data safety, health apps and Health Connect
- the store listing with screenshots from synthetic data
- an app icon: the manifest sets none, so Android shows its default icon
