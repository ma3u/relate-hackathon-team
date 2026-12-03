package red.mabu.klarbefund.sync

import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import red.mabu.klarbefund.healthgraph.FhirParser
import red.mabu.klarbefund.healthgraph.GraphSession
import red.mabu.klarbefund.healthgraph.KeyProtector
import red.mabu.klarbefund.healthgraph.VaultController
import red.mabu.klarbefund.healthgraph.VaultPaths
import java.io.File
import java.security.SecureRandom
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.spec.GCMParameterSpec

private class TestKeyProtector : KeyProtector {
    private val key = KeyGenerator.getInstance("AES").apply { init(256) }.generateKey()
    private val rng = SecureRandom()
    override val backendName: String = "Test KeyProtector"

    override fun protect(plaintext: ByteArray): ByteArray {
        val iv = ByteArray(12).also { rng.nextBytes(it) }
        val c = Cipher.getInstance("AES/GCM/NoPadding")
        c.init(Cipher.ENCRYPT_MODE, key, GCMParameterSpec(128, iv))
        return iv + c.doFinal(plaintext)
    }

    override fun unprotect(protectedBlob: ByteArray): ByteArray {
        val iv = protectedBlob.copyOfRange(0, 12)
        val c = Cipher.getInstance("AES/GCM/NoPadding")
        c.init(Cipher.DECRYPT_MODE, key, GCMParameterSpec(128, iv))
        return c.doFinal(protectedBlob.copyOfRange(12, protectedBlob.size))
    }
}

class SyncManagerTest {
    @get:Rule
    val tempFolder = TemporaryFolder()

    @Test
    fun encryptedPairingPersistenceAndDeltaSyncWorkEndToEnd() = runBlocking {
        val dir = tempFolder.newFolder("sync-mgr-test")
        val paths = VaultPaths(dir)
        val protector = TestKeyProtector()
        val storage = PairingStorage(paths.pairingDir, protector)

        var currentObsValue = 5.4
        val session = object : GraphSession {
            override fun query(cypher: String, params: Map<String, Any?>?): List<Map<String, Any?>> = when {
                cypher.contains("RETURN k.fingerprint AS f") -> listOf(mapOf("f" to "bdfa06f83440ea5a"))
                cypher.contains("RETURN c.version AS v") -> listOf(mapOf("v" to "test"))
                cypher.contains("MATCH (p:Patient)-[:HAS_DIAGNOSTIC_REPORT]->(dr:DiagnosticReport)") -> listOf(
                    mapOf(
                        "patientId" to "p1",
                        "birthYear" to 1980L,
                        "gender" to "female",
                        "reportResourceId" to "p1-rpt-1",
                        "reportId" to "rpt-1",
                        "status" to "final",
                        "effectiveDate" to "2026-09-04",
                    )
                )
                cypher.contains("-[:HAS_RESULT]->(o:Observation)") -> listOf(
                    mapOf(
                        "resourceId" to "p1-rpt-1-1",
                        "code" to "4548-4",
                        "loincDisplay" to "HbA1c",
                        "display" to "HbA1c",
                        "valueQuantity" to currentObsValue,
                        "unit" to "%",
                        "ucum" to true,
                        "effectiveDate" to "2026-09-04",
                        "status" to "preliminary",
                        "category" to "laboratory",
                    )
                )
                cypher.contains("o:Observation {sourceReport:") -> listOf(
                    mapOf(
                        "patientId" to "p1",
                        "code" to "40443-4",
                        "loincDisplay" to "Resting HR",
                        "display" to "Resting HR",
                        "valueQuantity" to 58.0,
                        "unit" to "/min",
                        "effectiveStart" to "2026-10-12T00:00:00Z",
                        "effectiveDate" to "2026-10-19T00:00:00Z",
                        "category" to "vital-signs",
                    )
                )
                else -> emptyList()
            }

            override fun <T> transaction(block: (GraphSession) -> T): T = block(this)
            override fun checkpoint() = Unit
            override fun close() = Unit
        }

        val pushedReports = ArrayList<String>()
        var wearablesPushes = 0
        val fakeTransport = object : ReceiverTransport {
            override fun fetchStatus(endpoint: PairingEndpoint) =
                ReceiverStatus("Win-Test", "health.rl", pushedReports.size + wearablesPushes)

            override fun pushRecord(endpoint: PairingEndpoint, reportId: String, fhirBundleJson: ByteArray): RecordUploadResult {
                val parsed = FhirParser.parseBundle(FhirParser.loadBundle(fhirBundleJson), reportId)
                assertEquals("p1", parsed.patientId)
                pushedReports.add(reportId)
                return RecordUploadResult(stored = parsed.observations.size, skipped = emptyList(), hubReady = parsed.hubReady)
            }

            override fun pushWearables(endpoint: PairingEndpoint, wearablesBundleJson: ByteArray): WearablesUploadResult {
                val (rows, skipped) = FhirParser.parseWearables(FhirParser.loadBundle(wearablesBundleJson), "p1")
                assertTrue(skipped.isEmpty())
                wearablesPushes++
                return WearablesUploadResult(stored = rows.size, skipped = emptyList())
            }
        }

        val controller = VaultController(
            paths = paths,
            keyProtector = protector,
            sessionFactory = { path, _ ->
                File(path).writeText("stub")
                session
            },
        )

        try {
            assertTrue(controller.unlockAndOpen(bypassGate = true))
            val mgr = SyncManager(controller, storage, fakeTransport)

            val fp = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
            val link = "klarbefund://relate?url=https%3A%2F%2F192.168.1.10%3A8787&token=StrongBearerToken_1234567890&fp=$fp&name=Win&store=health.rl"
            val status = mgr.pairWithLink(link)
            assertEquals("Win-Test", status.name)
            assertTrue(File(paths.pairingDir, "pairing.enc").exists())

            // Encrypted pairing reloads across manager instances
            val reloaded = PairingStorage(paths.pairingDir, protector).load()
            assertNotNull(reloaded)
            assertEquals("Win-Test", reloaded!!.endpoint.name)

            // First sync sends report + wearables
            val r1 = mgr.syncNow()
            assertEquals(1, r1.reportsSent)
            assertEquals(0, r1.reportsSkippedUnchanged)
            assertEquals(1, r1.wearableWeeksSent)
            assertFalse(r1.wearableSkippedUnchanged)

            // Second sync skips both because content hash is unchanged
            val r2 = mgr.syncNow()
            assertEquals(0, r2.reportsSent)
            assertEquals(1, r2.reportsSkippedUnchanged)
            assertEquals(0, r2.wearableWeeksSent)
            assertTrue(r2.wearableSkippedUnchanged)

            // Updating observation value changes hash -> re-sends report only
            currentObsValue = 5.6
            val r3 = mgr.syncNow()
            assertEquals(1, r3.reportsSent)
            assertEquals(0, r3.wearableWeeksSent)
            assertTrue(r3.wearableSkippedUnchanged)

            // Forget removes pairing.enc cleanly
            mgr.forgetTarget()
            assertFalse(mgr.state.value.isPaired)
            assertNull(PairingStorage(paths.pairingDir, protector).load())
        } finally {
            controller.close()
        }
    }

    private val fpA = "a".repeat(64)
    private val fpB = "b".repeat(64)

    private fun linkFor(fp: String, host: String = "192.168.1.10") =
        "klarbefund://relate?url=https%3A%2F%2F$host%3A8787&token=StrongBearerToken_1234567890&fp=$fp&name=Win&store=health.rl"

    private val statusOnlyTransport = object : ReceiverTransport {
        override fun fetchStatus(endpoint: PairingEndpoint) = ReceiverStatus("Win-Test", "health.rl", 0)
        override fun pushRecord(endpoint: PairingEndpoint, reportId: String, fhirBundleJson: ByteArray): RecordUploadResult =
            throw AssertionError("nothing is sent in this test")
        override fun pushWearables(endpoint: PairingEndpoint, wearablesBundleJson: ByteArray): WearablesUploadResult =
            throw AssertionError("nothing is sent in this test")
    }

    private fun lockedController(paths: VaultPaths, protector: KeyProtector) = VaultController(
        paths = paths,
        keyProtector = protector,
        sessionFactory = { _, _ -> throw IllegalStateException("the graph is not opened in this test") },
    )

    @Test
    fun autoSendIsOffForNewPairingsAndResetsWhenTheEndpointChanges() = runBlocking {
        val paths = VaultPaths(tempFolder.newFolder("auto-send-defaults"))
        val protector = TestKeyProtector()
        val storage = PairingStorage(paths.pairingDir, protector)
        val controller = lockedController(paths, protector)
        try {
            val mgr = SyncManager(controller, storage, statusOnlyTransport)

            mgr.pairWithLink(linkFor(fpA))
            var rec = storage.load()!!
            assertFalse(rec.autoSendReports)
            assertFalse(rec.autoSendWearables)
            assertFalse(mgr.state.value.pairedRecord!!.autoSendReports)
            assertNull(mgr.syncIfAutoEnabled())

            // Re-pairing the same receiver keeps what the person chose
            mgr.setAutoSend(reports = true, wearables = true)
            mgr.pairWithLink(linkFor(fpA))
            rec = storage.load()!!
            assertTrue(rec.autoSendReports)
            assertTrue(rec.autoSendWearables)

            // A new certificate fingerprint is a new receiver: both off again
            mgr.pairWithLink(linkFor(fpB))
            rec = storage.load()!!
            assertEquals(fpB, rec.endpoint.fingerprint)
            assertFalse(rec.autoSendReports)
            assertFalse(rec.autoSendWearables)

            // So is a new url with the same fingerprint
            mgr.setAutoSend(reports = true, wearables = true)
            mgr.pairWithLink(linkFor(fpB, host = "192.168.1.11"))
            rec = storage.load()!!
            assertEquals("https://192.168.1.11:8787", rec.endpoint.url)
            assertFalse(rec.autoSendReports)
            assertFalse(rec.autoSendWearables)
        } finally {
            controller.close()
        }
    }

    @Test
    fun storedPairingWithoutAutoSendValuesLoadsWithBothOff() {
        val paths = VaultPaths(tempFolder.newFolder("auto-send-missing"))
        val protector = TestKeyProtector()
        val json = """{"endpoint":{"url":"https://192.168.1.10:8787","token":"StrongBearerToken_1234567890",""" +
            """"fingerprint":"$fpA","name":"Win","store":"health.rl"},"pairedAtIso":"2026-09-01T00:00:00Z"}"""
        paths.pairingDir.mkdirs()
        File(paths.pairingDir, "pairing.enc").writeBytes(protector.protect(json.toByteArray(Charsets.UTF_8)))

        val loaded = PairingStorage(paths.pairingDir, protector).load()
        assertNotNull(loaded)
        assertFalse(loaded!!.autoSendReports)
        assertFalse(loaded.autoSendWearables)

        val fresh = PairedReceiverRecord(endpoint = loaded.endpoint, pairedAtIso = "2026-09-01T00:00:00Z")
        assertFalse(fresh.autoSendReports)
        assertFalse(fresh.autoSendWearables)
    }

    @Test
    fun pairingLinksArePreviewedAndPairOnlyAfterConfirmationWithAnUnlockedVault() = runBlocking {
        val paths = VaultPaths(tempFolder.newFolder("confirm-pairing"))
        val protector = TestKeyProtector()
        val storage = PairingStorage(paths.pairingDir, protector)
        val emptySession = object : GraphSession {
            override fun query(cypher: String, params: Map<String, Any?>?): List<Map<String, Any?>> = emptyList()
            override fun <T> transaction(block: (GraphSession) -> T): T = block(this)
            override fun checkpoint() = Unit
            override fun close() = Unit
        }
        val controller = VaultController(
            paths = paths,
            keyProtector = protector,
            sessionFactory = { path, _ ->
                File(path).writeText("stub")
                emptySession
            },
        )
        try {
            val mgr = SyncManager(controller, storage, statusOnlyTransport)

            // A link (e.g. from a web page) is only offered; nothing is stored
            mgr.offerPairingLink(linkFor(fpA))
            assertEquals(linkFor(fpA), mgr.pendingLink.value)
            val first = mgr.previewLink(mgr.pendingLink.value!!)
            assertNull(first.current)
            assertFalse(first.replacesExisting)
            assertEquals("https://192.168.1.10:8787", first.endpoint.url)
            assertNull(storage.load())

            // Confirming while the vault is sealed is refused
            try {
                mgr.confirmPairing(first)
                fail("Expected pairing to wait for an unlocked vault")
            } catch (_: IllegalStateException) {
                // Expected
            }
            assertNull(storage.load())
            assertFalse(mgr.state.value.isPaired)

            assertTrue(controller.unlockAndOpen(bypassGate = true))
            mgr.confirmPairing(first)
            mgr.dismissPendingLink()
            assertNull(mgr.pendingLink.value)
            assertEquals(fpA, storage.load()!!.endpoint.fingerprint)

            // A link for another receiver says it replaces the pairing, and changes nothing yet
            mgr.setAutoSend(reports = true, wearables = true)
            val other = mgr.previewLink(linkFor(fpB))
            assertTrue(other.replacesExisting)
            assertFalse(other.sameReceiver)
            assertEquals(fpA, other.current!!.fingerprint)
            assertEquals(fpA, storage.load()!!.endpoint.fingerprint)

            val again = mgr.previewLink(linkFor(fpA))
            assertTrue(again.sameReceiver)
            assertFalse(again.replacesExisting)

            mgr.confirmPairing(other)
            val replaced = storage.load()!!
            assertEquals(fpB, replaced.endpoint.fingerprint)
            assertFalse(replaced.autoSendReports)
            assertFalse(replaced.autoSendWearables)

            // Invalid links fail in the preview, before anything is contacted or stored
            try {
                mgr.previewLink("klarbefund://relate?url=https%3A%2F%2F8.8.8.8%3A8787&token=StrongBearerToken_1234567890&fp=$fpA")
                fail("Expected PairingLinkException for a public host")
            } catch (_: PairingLinkException) {
                // Expected
            }
            assertEquals(fpB, storage.load()!!.endpoint.fingerprint)
        } finally {
            controller.close()
        }
    }

    @Test
    fun pairingFileFromAnOlderWrappingKeyIsProtectedAgainOnLoad() {
        val paths = VaultPaths(tempFolder.newFolder("pairing-rewrap"))
        val inner = TestKeyProtector()
        var writeLegacy = true
        val protector = object : KeyProtector {
            override val backendName: String = "Test versioned"
            override fun protect(plaintext: ByteArray): ByteArray =
                byteArrayOf((if (writeLegacy) 1 else 2).toByte()) + inner.protect(plaintext)
            override fun unprotect(protectedBlob: ByteArray): ByteArray =
                inner.unprotect(protectedBlob.copyOfRange(1, protectedBlob.size))
            override fun needsRewrap(protectedBlob: ByteArray): Boolean = protectedBlob[0] == 1.toByte()
        }
        val storage = PairingStorage(paths.pairingDir, protector)
        val file = File(paths.pairingDir, "pairing.enc")
        storage.save(
            PairedReceiverRecord(
                endpoint = PairingLink.parse(linkFor(fpA)),
                pairedAtIso = "2026-09-01T00:00:00Z",
                autoSendReports = true,
            ),
        )
        assertEquals(1, file.readBytes()[0].toInt())

        writeLegacy = false
        val loaded = storage.load()!!
        assertEquals(fpA, loaded.endpoint.fingerprint)
        assertTrue(loaded.autoSendReports)
        assertEquals(2, file.readBytes()[0].toInt())
        assertEquals(loaded, storage.load())
    }
}
