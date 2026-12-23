# /// script
# requires-python = ">=3.10"
# dependencies = ["cryptography>=42"]
# ///
"""Writes fixtures/seal/vectors.json: the sealed transfer (docs/security/sealed-transfer.md) computed
by an implementation of its own, so the Swift, C# and Kotlin ones are tested against the same bytes.

    uv run scripts/make_seal_vectors.py          # write
    uv run scripts/make_seal_vectors.py --check  # compare

Everything here is made up: a fixed token, fixed "random" bytes and a body without health data.
"""
import base64
import hashlib
import hmac
import json
import sys
from pathlib import Path

from cryptography.hazmat.primitives import hashes
from cryptography.hazmat.primitives.ciphers.aead import AESGCM
from cryptography.hazmat.primitives.kdf.hkdf import HKDF

OUT = Path(__file__).resolve().parent.parent / "fixtures" / "seal" / "vectors.json"


def b64(data: bytes) -> str:
    return base64.urlsafe_b64encode(data).decode().rstrip("=")


def vector(method: str, path: str, report: str, body: str, status: int, reply: str, seed: int) -> dict:
    token = "example-token-for-the-tests-only-0123456789"
    session = bytes((seed + i) % 256 for i in range(32))
    salt = bytes((seed + 100 + i) % 256 for i in range(32))
    request_nonce = bytes((seed + 200 + i) % 256 for i in range(12))
    response_nonce = bytes((seed + 220 + i) % 256 for i in range(12))

    def key(use: str) -> bytes:
        return HKDF(hashes.SHA256(), 32, session + salt, f"klarbefund seal 1 {use}".encode()).derive(token.encode())

    context = f"klarbefund seal 1\n{method}\n{path}\n{report}\n".encode()
    tag = hmac.new(key("head"), context, hashlib.sha256).digest()
    sealed = request_nonce + AESGCM(key("request")).encrypt(request_nonce, body.encode(), context) if body else b""
    answer = response_nonce + AESGCM(key("response")).encrypt(
        response_nonce, reply.encode(), context + f"{status}\n".encode())
    return {
        "token": token, "session": b64(session), "salt": b64(salt),
        "method": method, "path": path, "report": report,
        "header": ".".join(["1", b64(session), b64(salt), b64(tag)]),
        "body": body, "sealedBody": b64(sealed),
        "status": status, "reply": reply, "sealedReply": b64(answer),
    }


text = json.dumps([
    vector("GET", "/v1/status", "", "", 200, '{"name":"Demo-Mac","observations":7,"store":"health.rl"}', 1),
    vector("POST", "/v1/record", "3f2a-report-uuid", '{"resourceType":"Bundle","note":"Größe µ"}', 201,
           '{"hubReady":0,"skipped":[],"stored":0}', 60),
    vector("POST", "/v1/wearables", "", '{"resourceType":"Bundle"}', 400, '{"error":"not a FHIR Bundle"}', 130),
], indent=2, ensure_ascii=False) + "\n"

if "--check" in sys.argv:
    sys.exit(0 if OUT.read_text(encoding="utf-8") == text else f"{OUT} is not what this script writes")
OUT.write_text(text, encoding="utf-8")
