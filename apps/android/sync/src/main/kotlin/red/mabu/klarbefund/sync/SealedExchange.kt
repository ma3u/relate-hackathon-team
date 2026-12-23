package red.mabu.klarbefund.sync

import java.security.GeneralSecurityException
import java.security.SecureRandom
import java.util.Base64
import javax.crypto.Cipher
import javax.crypto.Mac
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

/**
 * One request and its answer between this phone and the paired computer, encrypted and proven with the
 * token from the QR code, inside TLS (issue #75, docs/security/sealed-transfer.md). Port of
 * `swift/Sources/HealthGraph/SealedExchange.swift`, tested against `fixtures/seal/vectors.json`.
 *
 * Whoever could forge the receiver's certificate gets neither the token, which is never sent, nor a
 * value, and cannot answer in the receiver's name.
 */
class SealedExchange(
    token: String,
    session: ByteArray,
    method: String,
    path: String,
    report: String = "",
    salt: ByteArray = randomBytes(32),
) {
    private val context = "klarbefund seal 1\n$method\n$path\n$report\n".toByteArray(Charsets.UTF_8)
    private val requestKey = key(token, session, salt, "request")
    private val responseKey = key(token, session, salt, "response")

    /** The value of [HEADER]: version, session, salt, tag. */
    val header: String =
        listOf("1", encode(session), encode(salt), encode(hmac(key(token, session, salt, "head"), context)))
            .joinToString(".")

    fun sealRequest(body: ByteArray): ByteArray = seal(requestKey, body, context)

    fun openRequest(sealed: ByteArray): ByteArray = open(requestKey, sealed, context)

    /** The status is authenticated too, so nobody can turn "could not be written" into "stored". */
    fun sealResponse(body: ByteArray, status: Int): ByteArray = seal(responseKey, body, withStatus(status))

    /** Throws a [GeneralSecurityException] for anything but this request's answer. */
    fun openResponse(sealed: ByteArray, status: Int): ByteArray = open(responseKey, sealed, withStatus(status))

    private fun withStatus(status: Int) = context + "$status\n".toByteArray(Charsets.UTF_8)

    companion object {
        /** The request header that proves the token; on a response it marks a sealed body. */
        const val HEADER = "X-Klarbefund-Seal"
        const val SESSION_PATH = "/v1/session"
        private const val NONCE = 12
        private const val TAG = 16

        /** 32 bytes from base64url without padding, or null. */
        fun decode(text: String): ByteArray? =
            runCatching { Base64.getUrlDecoder().decode(text) }.getOrNull()?.takeIf { it.size == 32 }

        fun encode(bytes: ByteArray): String = Base64.getUrlEncoder().withoutPadding().encodeToString(bytes)

        private fun randomBytes(count: Int) = ByteArray(count).also { SecureRandom().nextBytes(it) }

        private fun hmac(key: ByteArray, data: ByteArray): ByteArray =
            Mac.getInstance("HmacSHA256").apply { init(SecretKeySpec(key, "HmacSHA256")) }.doFinal(data)

        /** HKDF-SHA256 (RFC 5869) for one block of 32 bytes. */
        private fun key(token: String, session: ByteArray, salt: ByteArray, use: String): ByteArray {
            require(session.size == 32 && salt.size == 32) { "The session and the salt are 32 bytes each" }
            val extracted = hmac(session + salt, token.toByteArray(Charsets.UTF_8))
            return hmac(extracted, "klarbefund seal 1 $use".toByteArray(Charsets.UTF_8) + 1)
        }

        private fun seal(key: ByteArray, plain: ByteArray, context: ByteArray): ByteArray {
            val nonce = randomBytes(NONCE)
            return nonce + cipher(Cipher.ENCRYPT_MODE, key, nonce, context).doFinal(plain)
        }

        private fun open(key: ByteArray, sealed: ByteArray, context: ByteArray): ByteArray {
            if (sealed.size < NONCE + TAG) throw GeneralSecurityException("Too short to be sealed")
            return cipher(Cipher.DECRYPT_MODE, key, sealed.copyOf(NONCE), context)
                .doFinal(sealed, NONCE, sealed.size - NONCE)
        }

        private fun cipher(mode: Int, key: ByteArray, nonce: ByteArray, context: ByteArray): Cipher =
            Cipher.getInstance("AES/GCM/NoPadding").apply {
                init(mode, SecretKeySpec(key, "AES"), GCMParameterSpec(TAG * 8, nonce))
                updateAAD(context)
            }
    }
}
