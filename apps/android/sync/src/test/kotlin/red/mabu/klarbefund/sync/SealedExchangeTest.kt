package red.mabu.klarbefund.sync

import org.json.JSONArray
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test
import java.io.File
import java.security.GeneralSecurityException
import java.util.Base64

class SealedExchangeTest {
    private val vectors: File = generateSequence(File(".").canonicalFile) { it.parentFile }
        .map { File(it, "fixtures/seal/vectors.json") }
        .first { it.isFile }

    /** The same bytes as the independent Python implementation (scripts/make_seal_vectors.py). */
    @Test
    fun matchesTheVectors() {
        val all = JSONArray(vectors.readText())
        assertEquals(3, all.length())
        for (i in 0 until all.length()) {
            val v = all.getJSONObject(i)
            fun bytes(name: String): ByteArray = Base64.getUrlDecoder().decode(v.getString(name))
            val exchange = SealedExchange(
                token = v.getString("token"),
                session = bytes("session"),
                method = v.getString("method"),
                path = v.getString("path"),
                report = v.getString("report"),
                salt = bytes("salt"),
            )
            assertEquals(v.getString("header"), exchange.header)
            if (v.getString("body").isNotEmpty()) {
                assertEquals(v.getString("body"), String(exchange.openRequest(bytes("sealedBody")), Charsets.UTF_8))
            }
            assertEquals(
                v.getString("reply"),
                String(exchange.openResponse(bytes("sealedReply"), v.getInt("status")), Charsets.UTF_8),
            )
        }
    }

    @Test
    fun refusesWhatWasChanged() {
        val exchange = SealedExchange("a", ByteArray(32), "POST", "/v1/record")
        val body = "values".toByteArray()
        assertArrayEquals(body, exchange.openRequest(exchange.sealRequest(body)))
        val reply = exchange.sealResponse(body, 201)
        assertArrayEquals(body, exchange.openResponse(reply, 201))
        refused { exchange.openResponse(reply, 500) }
        refused { exchange.openRequest(reply) }
        refused { exchange.openResponse(ByteArray(5), 201) }
        reply[reply.size - 1] = (reply.last().toInt() xor 1).toByte()
        refused { exchange.openResponse(reply, 201) }
        val next = SealedExchange("a", ByteArray(32), "POST", "/v1/record")
        assertNotEquals(exchange.header, next.header)
        refused { next.openResponse(exchange.sealResponse(body, 201), 201) }
    }

    @Test
    fun theCodeAndTheStoredPairingKeepTheSeal() {
        val fp = "ab".repeat(32)
        val link = "klarbefund://relate?url=https%3A%2F%2F192.168.1.42%3A8787&token=StrongBearerToken_1234567890&fp=$fp"
        assertEquals(false, PairingLink.parse(link).sealed)
        val sealed = PairingLink.parse("$link&seal=1")
        assertTrue(sealed.sealed)
        assertEquals(sealed, PairingLink.parse(PairingLink.format(sealed)))
    }

    private fun refused(open: () -> ByteArray) {
        try {
            open()
            fail("Expected a refusal")
        } catch (_: GeneralSecurityException) {
            // Expected
        }
    }
}
