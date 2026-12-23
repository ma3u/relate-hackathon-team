# Klarbefund for Android

Android companion app, native Neo4j Relate JNI bridge, Keystore-sealed sovereign health graph, and pinned-TLS desktop pairing sender (`red.mabu.klarbefund`).

**Get the beta:** [appdistribution.firebase.dev/i/794c9bdb3de357e0](https://appdistribution.firebase.dev/i/794c9bdb3de357e0) (Firebase App Distribution: sign in with a Google account, then install through the App Tester app). QR code: [`docs/img/klarbefund/android-beta-qr.svg`](../../docs/img/klarbefund/android-beta-qr.svg).

## Modules & Architecture (`Steps 6–10`)

- **`:relate-android` (`red.mabu.klarbefund.relate`)**
  - C11 JNI bridge (`klarbefund_relate_jni.c`) wrapping Relate C ABI v2 (`relate_abi_version() == 2`) with `-DANDROID_STL=none`, `-Wall -Wextra -Werror`, local reference cleanup in result loops, and 16 KB ELF alignment (`-Wl,-z,max-page-size=16384`).
  - Kotlin wrapper (`RelateDatabase`, `RelateConnection`, `RelateException`) supporting parameterized Cypher queries, `begin`/`commit`/`rollback`, `transaction { ... }`, checkpoints, read-only opens, and ADR-0502 JSON error parsing.
- **`:health-graph` (`red.mabu.klarbefund.healthgraph`)**
  - Kotlin domain & storage layer matching `health_graph/*.py`, `swift/Sources/HealthGraph/`, and `apps/windows/HealthGraph/`.
  - Generated canonical Cypher & dataset loaders (`generated/{Cypher,KnowledgeData,AnamnesisData,ProtocolData}.g.kt` + `*.json` resources) generated via `scripts/gen_kotlin_cypher.py`.
  - `FhirParser` & `FhirBundleExporter`: FHIR R4 Bundle parsing/export, LOINC/UCUM/NCBI Taxonomy mapping, 14 `WearableMetrics` weekly validations, repeat collapse, and deterministic SHA-256 `rpt-...` IDs (`pythonDumps` parity).
  - `HealthStore`: schema init, idempotent FHIR report & wearable import, OMOP transforms, knowledge & protocol seeding, named queries (`Queries.ALL`), and node count summaries.
  - Encryption at rest (`VaultSeal` `"KLBS1"` AES-256-GCM with atomic writes, WAL cleanup, and crash recovery) using a non-exportable AES-256-GCM wrapping key in `AndroidKeyStore` (`AndroidKeystoreProtector` `"KBA2"`, StrongBox HSM preferred with TEE fallback) that requires an unlocked device. Installs from before that keep their old `"KBA1"` key for reading; the wrapped graph key and `pairing.enc` are re-protected with the new key on first use. While unlocked, `VaultController` holds the unwrapped graph key so sealing on screen-off works after the device has locked.
  - Access gating & auto-seal (`BiometricUnlockGate` via API 28+ `BiometricPrompt` / device credential, `VaultController` single-thread store serialization, `VaultLifecycleObserver` auto-sealing on background and `ACTION_SCREEN_OFF`).
- **`:sync` (`red.mabu.klarbefund.sync`)**
  - `PairingLink`: strict parser/validator for `klarbefund://relate?url=...&token=...&fp=...&name=...&store=...&seal=1` requiring `https://`, RFC 1918 private / loopback / link-local / `.local` hosts only (rejecting CGNAT `100.64.0.0/10`, public IPs, and embedded credentials), 64-hex SHA-256 certificate pins, and bearer token validation.
  - `PairingStorage`: stores target credentials, certificate pin, auto-send toggles, and SHA-256 report delta hashes encrypted in `pairing/pairing.enc` via `KeyProtector`.
  - `PinnedReceiverClient`: TLS 1.2+ HTTPS client whose trust is the constant-time X.509 DER SHA-256 leaf pin (plus `serverAuth` EKU when present), as on the iPhone and Mac. Validity dates and SAN/hostname matching are deliberately not checked: the receiver's self-signed certificate is never rotated and the Mac bakes its LAN IP into the SANs once; the hostname verifier accepts only a pinned leaf.
  - `SealedExchange`: encrypts each request and answer with the token from the QR code, inside TLS, so the token itself is not sent ([how it works](../../docs/security/sealed-transfer.md)).
  - `KeyExchangeProbe`: Android has no public API that names the negotiated key exchange, so `fetchStatus` does one extra pinned handshake and reads the group from the unencrypted hello messages. The dashboard shows whether the transfer has ML-KEM (X25519MLKEM768) and, if not, whether the phone or the computer is missing it. It warns only: sending goes on (issue #75).
  - `SyncManager` & `QrCameraAnalyzer`: offline CameraX + ZXing QR decoder (light and dark mode matrices), differential sync over `GET /v1/status`, `POST /v1/record` (`X-Klarbefund-Report`), and `POST /v1/wearables`.
- **`:ingest` (`red.mabu.klarbefund.ingest`)**
  - `AnalyteDictionary` & `LabReportOcrParser`: offline German & English lab analyte dictionary aligned with `reference_ranges.json`, localized number/comparator/UCUM parser, and FHIR R4 `"collection"` Bundle serializer setting `epa-ingest-source-kind = "ocr-transcribed"`, `epa-ingest-ocr-confidence`, `epa-ingest-verified-by-patient`, and `epa-ingest-original-reading` on edits while encoding unmapped analytes via `data-absent-reason = "not-applicable"` without inventing LOINC codes.
  - `OnDeviceReportScanner`: bundled offline ML Kit Latin text recognition (`com.google.mlkit:text-recognition:16.0.1`, 16 KB ELF aligned on `arm64-v8a` & `x86_64`), horizontal row table reconstruction, built-in `PdfRenderer` PDF rasterization, `ImageDecoder` bitmap handling, and direct FHIR JSON Bundle classification.
  - `WearableWeeklyAggregator` & `HealthConnectReader`: read-only `androidx.health.connect:connect-client:1.1.0` integration reading 11 Health Connect record types and aggregating ISO Monday–Sunday weekly averages into FHIR R4 Bundles across Klarbefund's 14 wearable LOINC metrics.
- **`:app` (`red.mabu.klarbefund`)**
  - Compose Vault & Sync Dashboard (`MainActivity`) + CameraX live QR scanner (`QrScannerDialog`) + Step 9 ingestion cards (`Step9IngestSection`), editable OCR verification review dialog (`OcrReviewDialog`), Health Connect privacy rationale (`PrivacyRationaleActivity`), and `klarbefund://relate` deep-link intent handling (`singleTop`, `onNewIntent`). A link from a deep link, QR scan or paste never pairs by itself: the app shows the receiver's address and short certificate fingerprint (and whether it replaces the current pairing) and pairs only after the person confirms, with the vault unlocked. Auto-send toggles start off for every new receiver.
  - `android:allowBackup="false"`, `android:usesCleartextTraffic="false"`, `backup_rules.xml`, `data_extraction_rules.xml`, and private `FileProvider` (`file_paths.xml`).
  - Android instrumentation suites (`RelateNativeInstrumentedTest`, `HealthVaultInstrumentedTest`, `SyncInstrumentedTest`, `OcrAndHealthConnectInstrumentedTest`, `Step10SyncMatrixInstrumentedTest`).
  - R8 minification & resource shrinking (`isMinifyEnabled = true`, `isShrinkResources = true`, `app/proguard-rules.pro`) enabled on `release` builds with 16 KB ELF + `ZIP_STORED` alignment across all 12 packaged native binaries (`arm64-v8a`, `x86_64`).

## Building Native Relate Libraries (`librelate_ffi.so`)

Needs a checkout of [relatedb/relate](https://github.com/relatedb/relate) at `v1.5.0`, Rust 1.99.1 with both Android targets, and the NDK:

```bash
python3 apps/android/scripts/build_relate_android.py --relate-src ../relate --rust "$(rustc +1.99.1 --print sysroot)" --ndk "$ANDROID_HOME/ndk/27.3.13750724"
```

Stages 16 KB-aligned `librelate_ffi.so` (`arm64-v8a`, `x86_64`) and `relate.h` (both gitignored) under `apps/android/relate-android/src/main/`.

## Regenerating Canonical Cypher & Datasets

```powershell
python scripts/gen_kotlin_cypher.py
python scripts/gen_kotlin_cypher.py --check
```

## Building APKs & Running Host + Connected Emulator Tests

```powershell
cd apps/android
.\gradlew.bat :relate-android:testDebugUnitTest :health-graph:testDebugUnitTest :sync:testDebugUnitTest :ingest:testDebugUnitTest :app:assembleRelease :app:assembleDebug :app:assembleDebugAndroidTest --no-daemon
python scripts/verify_native_apk.py --release
python scripts/verify_native_apk.py --run-connected
```

## Signing Beta Releases for Firebase App Distribution

CI (job `release-package` in [`android.yml`](../../.github/workflows/android.yml)) builds the App Bundle and the APK unsigned, runs the instrumented tests on an Android 16 emulator and starts the release app there. The texts and steps for the next release are in [`store/release-1.0.0-beta.2.md`](store/release-1.0.0-beta.2.md). To build and sign it yourself:

Keep your `.jks` keystore strictly outside git. Set the release signing environment variables (or Gradle properties `klarbefundKeystorePath`, `klarbefundKeystorePassword`, `klarbefundKeyAlias`, `klarbefundKeyPassword`, optional `KLARBEFUND_VERSION_CODE` / `KLARBEFUND_VERSION_NAME`) before running `:app:assembleRelease`:

```powershell
$env:KLARBEFUND_KEYSTORE_PATH = "$env:USERPROFILE\.android\klarbefund-beta-release.jks"
$env:KLARBEFUND_KEYSTORE_PASSWORD = Get-Content "$env:USERPROFILE\.android\klarbefund-beta-release.pass" -Raw
$env:KLARBEFUND_KEY_ALIAS = "klarbefund-beta"
.\gradlew.bat :app:assembleRelease --no-daemon
python scripts/verify_native_apk.py --release
```
