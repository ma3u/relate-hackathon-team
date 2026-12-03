package red.mabu.klarbefund.relate

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class RelateContractTest {
    @Test
    fun parsesAdr0502ErrorJson() {
        val raw = """
            {
              "code": "ConstraintViolation",
              "gql_status": "22N41",
              "stage": "execute",
              "retryable": true,
              "message": "Unique constraint violation on Patient.id"
            }
        """.trimIndent()

        val ex = RelateException.fromNativeMessage(raw)
        assertEquals("Unique constraint violation on Patient.id", ex.message)
        assertEquals("ConstraintViolation", ex.code)
        assertEquals("22N41", ex.gqlStatus)
        assertEquals("execute", ex.stage)
        assertTrue(ex.retryable)
    }

    @Test
    fun fallsBackCleanlyOnPlainOrBlankMessages() {
        val plain = RelateException.fromNativeMessage("read-only transaction")
        assertEquals("read-only transaction", plain.message)
        assertNull(plain.code)
        assertNull(plain.gqlStatus)
        assertNull(plain.stage)
        assertFalse(plain.retryable)

        val malformed = RelateException.fromNativeMessage("{not valid json")
        assertEquals("{not valid json", malformed.message)
        assertNull(malformed.code)

        val blank = RelateException.fromNativeMessage("   ")
        assertEquals("Relate native error", blank.message)

        val missing = RelateException.fromNativeMessage(null)
        assertEquals("Relate native error", missing.message)
    }
}
