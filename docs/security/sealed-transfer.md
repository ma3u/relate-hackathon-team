# Sealed transfer from the phone to the computer

Part of [issue #75](https://github.com/ma3u/relate-hackathon-team/issues/75), phase 2. On TestFlight since
23 December 2026 with iPhone build 30 and Mac build 26; in the Windows and Android apps with their next release.

## Why

The phone pins the computer's certificate from the QR code. That pin says which public key to trust, not who holds the
private key. Someone who can compute the private key from the certificate (the concern of December 2026) could stand
between phone and computer, end the TLS connection, and read the bearer token and the values.

Two fixes were planned. Neither is possible on all four platforms today:

| Planned fix | What stops it (checked on 23 December 2026) |
|---|---|
| ML-DSA certificates | Apple's TLS client does not offer ML-DSA. On macOS 27.3, `URLSession` reaches an OpenSSL 3.5 server with a P-384 certificate; with an ML-DSA-65 certificate the handshake fails, and the client's list of signature algorithms holds only ECDSA and RSA. |
| Token bound to the TLS session (exporter, RFC 9266) | `URLSession` on the iPhone has no exporter. Android has one from version 12 (the app runs from 9). We found none documented for .NET's `SslStream`. |

The QR code already gives both sides the same 256 random bits, without the network. So the token no longer travels: it
becomes the key. This is symmetric cryptography, which the warning does not concern, and it works the same everywhere.

## What it does

Inside the pinned TLS connection, for each request:

1. The phone asks `GET /v1/session`. The receiver answers `{"session": "<32 random bytes>"}`, new with each start. No secret.
2. The phone picks a 32-byte salt and derives three keys with HKDF-SHA256: input is the token, salt is `session || salt`,
   info is `klarbefund seal 1 head`, `… request` or `… response`.
3. It sends the header `X-Klarbefund-Seal: 1.<session>.<salt>.<tag>` (base64url without padding). The tag is an
   HMAC-SHA256 with the head key over the context: `klarbefund seal 1\n<method>\n<path>\n<report id>\n`.
4. A body is sealed with AES-256-GCM and the request key: `nonce (12) || ciphertext || tag (16)`. The context is
   authenticated along with it.
5. The receiver checks the tag from the request's head, before it reads the body. It takes each salt once.
6. The answer, errors included, is sealed with the response key; context and HTTP status are authenticated along with it.
   The phone believes only an answer that opens.

| Someone in the middle with a forged certificate | Result |
|---|---|
| reads the connection | no token, no values. They see the paths, sizes, times and the report's random id |
| answers in the computer's name | the phone reports an error and keeps the report as not sent |
| changes a request or an answer | refused |
| sends a recorded request again | refused with 409, also after the receiver has started again |

## Old and new versions together

| Phone app | Computer app | What happens |
|---|---|---|
| new | new | sealed |
| old | new | as before: token in the header, inside TLS |
| new | old (or the Python receiver) | as before, but only on a pairing that has never sealed |

- The new QR code carries `seal=1`. The phone then never falls back.
- An older pairing finds out by itself, and insists on the seal after the first sealed answer.
- Until that first sealed answer, someone with a forged certificate could still claim to be an old receiver.
- A token that an old version has already sent stays as it is. **A new pairing code makes a new token, and is worth
  making once after the update.** The apps on the computer already ask for one when the certificate is on P-256.

## Limits

- Whoever sees the QR code has the token, as before.
- `POST /v1/analyses` (anamnesis answers and assessments, both ways) is the first request whose answer holds health data
  from the computer. It is accepted sealed only, never with the token in the header. Whoever has the token could therefore
  read the answers and assessments stored on the Mac; before, the receiver only ever gave out counts.
- The seal alone has no forward secrecy: whoever gets the token later and has recorded the sealed bytes could open them.
  TLS is around it, with ML-KEM where both sides have it.
- The USB cable path is unchanged: loopback on the phone, no public-key cryptography.
- The Python receiver ([`health_graph/receiver.py`](../../health_graph/receiver.py)) does not seal. Its code has no `seal=1`.

## Where

| | Code | Tests |
|---|---|---|
| iPhone, Mac | [`SealedExchange.swift`](../../swift/Sources/HealthGraph/SealedExchange.swift), [`SealedRequest.swift`](../../swift/Sources/HealthGraph/SealedRequest.swift), [`ReceiverCore.swift`](../../swift/mac/Sources/HealthGraphReceiver/ReceiverCore.swift) | [`SealedExchangeTests.swift`](../../swift/Tests/HealthGraphTests/SealedExchangeTests.swift), [`SealedTransferTests.swift`](../../swift/mac/Tests/HealthGraphReceiverTests/SealedTransferTests.swift) |
| Windows | [`SealedExchange.cs`](../../apps/windows/HealthGraphReceiver/SealedExchange.cs), [`ReceiverCore.cs`](../../apps/windows/HealthGraphReceiver/ReceiverCore.cs) | [`ReceiverAndSecurityTests.cs`](../../apps/windows/HealthGraphReceiver.Tests/ReceiverAndSecurityTests.cs) |
| Android | [`SealedExchange.kt`](../../apps/android/sync/src/main/kotlin/red/mabu/klarbefund/sync/SealedExchange.kt), [`PinnedReceiverClient.kt`](../../apps/android/sync/src/main/kotlin/red/mabu/klarbefund/sync/PinnedReceiverClient.kt) | [`SealedExchangeTest.kt`](../../apps/android/sync/src/test/kotlin/red/mabu/klarbefund/sync/SealedExchangeTest.kt), [`PinnedReceiverClientTest.kt`](../../apps/android/sync/src/test/kotlin/red/mabu/klarbefund/sync/PinnedReceiverClientTest.kt) |

All three languages are checked against [`fixtures/seal/vectors.json`](../../fixtures/seal/vectors.json), written by a
separate Python implementation: `uv run scripts/make_seal_vectors.py --check`.

The design is our own combination of standard parts, and no outside cryptographer has reviewed it.
