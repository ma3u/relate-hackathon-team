# Cryptography in Klarbefund

What we use, where, and whether the warning of 2 December 2026 concerns it ([issue #75](https://github.com/ma3u/relate-hackathon-team/issues/75)).
Read from the code and, for the hosts, measured with OpenSSL 3.5 on 23 December 2026. Change this file with the code.

**How to read the last column**

- ✅ not concerned: symmetric encryption, hashes, random secrets, or ML-KEM
- 🟡 public-key cryptography from before the new NIST standards, but not the only protection
- 🔴 it is the only protection

On TestFlight since 23 December 2026: iPhone build 30 and Mac build 26. "Next release" means: merged here, not yet in the Windows
and Android apps people have.

## Health data on its way

| Path | What protects it | |
|---|---|---|
| Phone to Mac or Windows, content and token | iPhone build 30 with Mac build 26; Windows and Android from the next release: [sealed](sealed-transfer.md) with the token from the QR code (HKDF-SHA256, HMAC-SHA256, AES-256-GCM), inside TLS | ✅ |
| The same with an app from before, on either side | TLS and the pinned certificate alone | 🟡 with ML-KEM, 🔴 without |
| … key exchange of that TLS | X25519MLKEM768 with macOS 26, iOS 26 and Android versions that offer it; Windows only when switched on; otherwise X25519 or another classical curve | ✅ / 🟡 |
| … certificate of that TLS | ECDSA P-384 for new pairings (Mac build 26; Windows next release), P-256 for older ones; pinned by SHA-256. ML-DSA waits for Apple | 🟡 |
| iPhone to Mac by USB cable | The cable and the phone's loopback; the token is compared, nothing is encrypted | no cryptography |
| iPhone to the EHDS hub (`ehds`, `auth.ehds`) | TLS 1.3, X25519MLKEM768, certificate ECDSA P-384 | 🟡 certificate |
| … between our proxy and the hub, inside Azure | X25519 and RSA-2048 | 🔴 |
| iPhone to an AI provider, when the person asks | The provider's TLS. We do not choose it and have not measured it here | provider |

## Health data at rest

| Where | What protects it | |
|---|---|---|
| iPhone, reports ([`ReportStore.swift`](../../apps/ios/Sources/MeinBefund/ReportStore.swift)) | AES-256-GCM, key in the Keychain, this device only | ✅ |
| Mac, graph ([`Seal.swift`](../../apps/mac/Klarbefund/Seal.swift)) | AES-256-GCM, key in the data protection keychain, this Mac only | ✅ |
| Windows, graph ([`Seal.cs`](../../apps/windows/HealthGraphReceiver/Seal.cs)) | AES-256-GCM | ✅ |
| Windows, that key, the pairing key and the token ([`KeyProtection.cs`](../../apps/windows/HealthGraphReceiver/KeyProtection.cs)) | Next release: DPAPI around an RSA-2048 envelope from the TPM. Before: the envelope alone, or DPAPI alone without a TPM | ✅ / 🔴 before |
| Android, graph ([`VaultSeal.kt`](../../apps/android/health-graph/src/main/kotlin/red/mabu/klarbefund/healthgraph/VaultSeal.kt)) and its key ([`KeyProtector.kt`](../../apps/android/health-graph/src/main/kotlin/red/mabu/klarbefund/healthgraph/KeyProtector.kt)) | AES-256-GCM, key in the Android Keystore (StrongBox or TEE) | ✅ |
| Command line, vault ([`health_vault.sh`](../../scripts/health_vault.sh)) | Disk image with AES-256 | ✅ |

## Signing in and identity

| What | Algorithm | |
|---|---|---|
| Pairing token | 256 random bits, compared in constant time | ✅ |
| Sign-in on the iPhone ([`OIDCSession.swift`](../../apps/ios/Sources/MeinBefund/OIDCSession.swift)) | OpenID Connect with PKCE (SHA-256). The tokens are signed by the identity provider | 🟡 provider |
| App Attest, for an EHDS account | Apple's own signature, checked by the hub | 🟡 Apple |
| App Store Connect uploads ([`client.py`](../../apps/ios/appstore/client.py)) | ES256 (P-256), Apple allows nothing else here. No health data | 🟡 Apple |
| Code signing for the App Store, TestFlight and the Windows package | The platforms' signatures | 🟡 platforms |

## Websites

| Host | Measured | |
|---|---|---|
| `klarbefund.mabu.red` (GitHub Pages) | TLS 1.3, X25519MLKEM768, RSA signature. No health data | 🟡 certificate |
| `ehds.mabu.red`, `auth.ehds.mabu.red` | TLS 1.3, X25519MLKEM768, ECDSA P-384 | 🟡 certificate |

[`pq_tls_check.sh`](../../scripts/pq_tls_check.sh) checks the hosts' key exchange every Monday.

## Hashes that protect nothing

SHA-256 for report ids, content fingerprints and caches, SHA-1 for UUIDs of version 5
([`FhirBundle.swift`](../../apps/ios/Sources/Shared/FhirBundle.swift)) and for ids of studies
([`knowledge.py`](../../health_graph/knowledge.py)), MD5 where App Store Connect asks for it
([`push.py`](../../apps/ios/appstore/push.py)). None of them guards a secret.

## Libraries

| Where | Library |
|---|---|
| iPhone, Mac app | Apple CryptoKit, Security, Network. Nothing bundled |
| Mac command line | the same, and BoringSSL for TLS (swift-nio-ssl) |
| Windows | .NET cryptography on Windows CNG, Schannel for TLS |
| Android | the platform's Conscrypt and Keystore. Conscrypt from Maven only in tests |
| Python tools | `hashlib`, `hmac`, `secrets`, `ssl`; the `openssl` command for certificates |

## Still open

1. **ML-DSA certificates**, as soon as Apple's TLS accepts them. With the seal, health data no longer waits for this.
2. **The leg between our proxy and the EHDS hub** ([MVHD issue 1465](https://github.com/ma3u/MinimumViableHealthDataspacev2/issues/1465)).
3. **The next Windows and Android releases**: until then, people there have the older protection.
