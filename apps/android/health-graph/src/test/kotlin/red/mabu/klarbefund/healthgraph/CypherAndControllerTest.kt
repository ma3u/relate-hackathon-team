package red.mabu.klarbefund.healthgraph

import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import red.mabu.klarbefund.healthgraph.generated.AnamnesisData
import red.mabu.klarbefund.healthgraph.generated.Cypher
import red.mabu.klarbefund.healthgraph.generated.KnowledgeData
import red.mabu.klarbefund.healthgraph.generated.ProtocolData
import red.mabu.klarbefund.healthgraph.generated.Queries
import java.io.File

private class FakeGraphSession(private val storeFile: File) : GraphSession {
    val executedQueries = ArrayList<String>()
    var closed = false

    init {
        if (!storeFile.exists()) {
            storeFile.writeBytes("SYNTHETIC_RELATE_STORE".toByteArray())
        }
    }

    override fun query(cypher: String, params: Map<String, Any?>?): List<Map<String, Any?>> {
        executedQueries.add(cypher)
        return when {
            cypher.contains("RETURN k.fingerprint AS f") -> emptyList()
            cypher.contains("RETURN c.version AS v") -> emptyList()
            cypher.contains("UNWIND \$rows AS r") -> listOf(mapOf("stored" to 2L))
            cypher == Queries.ALL.getValue("stats").cypher -> listOf(
                mapOf("label" to "Patient", "n" to 1L),
                mapOf("label" to "DiagnosticReport", "n" to 1L),
                mapOf("label" to "LoincCode", "n" to 6L),
            )
            cypher.contains("WHERE o.sourceReport IS NULL") -> listOf(mapOf("n" to 7L))
            cypher.contains("o:Observation {sourceReport:") -> listOf(mapOf("n" to 16L))
            else -> emptyList()
        }
    }

    override fun <T> transaction(block: (GraphSession) -> T): T = block(this)

    override fun checkpoint() {
        storeFile.appendBytes(byteArrayOf())
    }

    override fun close() {
        closed = true
    }
}

private class FakeUnlockGate(
    var nextApprove: Boolean,
    var capability: BiometricCapability = BiometricCapability(
        canAuthenticate = true,
        hardwareBacked = true,
        statusText = "Test Strong Biometrics Ready",
    ),
) : VaultUnlockGate {
    override fun checkCapability(): BiometricCapability = capability

    override suspend fun verifyUnlock(reason: String): UnlockAttemptResult =
        if (nextApprove) {
            UnlockAttemptResult(true, capability.hardwareBacked, "Approved: $reason")
        } else {
            UnlockAttemptResult(false, capability.hardwareBacked, "Denied by user")
        }
}

class CypherAndControllerTest {
    @get:Rule
    val tempFolder = TemporaryFolder()

    @Test
    fun generatedCypherAndResourcesLoadCleanly() {
        val schemaStatements = HealthStore.statements(Cypher.SCHEMA)
        assertTrue(schemaStatements.size >= 25)
        assertTrue(schemaStatements.all { !it.startsWith("//") && !it.endsWith(";") })

        val omopStatements = HealthStore.statements(Cypher.OMOP)
        assertTrue(omopStatements.isNotEmpty())
        assertNotNull(Queries.ALL["stats"])

        val knowledgeJson = JsonHelpers.parseObject(KnowledgeData.loadJson())
        assertTrue(knowledgeJson.getObjects("risks").isNotEmpty())
        assertTrue(knowledgeJson.getObjects("studies").isNotEmpty())
        assertEquals("bdfa06f83440ea5a", KnowledgeData.FINGERPRINT)

        val protocolJson = JsonHelpers.parseObject(ProtocolData.loadJson())
        assertTrue(protocolJson.getObjects("rows").isNotEmpty())
        assertTrue(ProtocolData.VERSION.isNotBlank())

        val anamnesisJson = JsonHelpers.parseObject(AnamnesisData.loadJson())
        assertTrue(anamnesisJson.getObjects("groups").isNotEmpty())
    }

    @Test
    fun controllerRefusesGateDenialAndSealsCleanlyAfterUnlock() = runBlocking {
        val vaultDir = tempFolder.newFolder("controller-vault")
        val paths = VaultPaths(vaultDir)
        val gate = FakeUnlockGate(nextApprove = false)
        var latestSession: FakeGraphSession? = null

        val controller = VaultController(
            paths = paths,
            keyProtector = InMemoryTestKeyProtector(),
            unlockGate = gate,
            sessionFactory = { path, _ -> FakeGraphSession(File(path)).also { latestSession = it } },
        )

        try {
            // Denied unlock stays locked and does not open database
            assertFalse(controller.unlockAndOpen())
            assertFalse(controller.state.value.isUnlocked)
            assertFalse(paths.storeFile.exists())
            assertEquals("Denied by user", controller.state.value.problem)

            // Approved unlock initializes schema, seeds data, and updates counts
            gate.nextApprove = true
            assertTrue(controller.unlockAndOpen())
            assertTrue(controller.state.value.isUnlocked)
            assertEquals(1, controller.state.value.counts.patients)
            assertEquals(7, controller.state.value.counts.values)
            assertEquals(16, controller.state.value.counts.weeks)
            assertTrue(latestSession!!.executedQueries.any { it.contains("CONSTRAINT patient_id") })

            // Lock seals store -> health.rl.sealed and removes plaintext health.rl
            controller.lockAndSeal()
            assertFalse(controller.state.value.isUnlocked)
            assertTrue(latestSession!!.closed)
            assertFalse(paths.storeFile.exists())
            assertTrue(paths.sealedFile.exists())

            // Re-unlock unseals cleanly
            assertTrue(controller.unlockAndOpen())
            assertTrue(controller.state.value.isUnlocked)
            assertTrue(paths.storeFile.exists())
            assertFalse(paths.sealedFile.exists())

            // Re-seal verifies operations refuse while locked
            controller.lockAndSeal()
            var lockedRefused = false
            try {
                controller.queryObjects("MATCH (n) RETURN count(n)")
            } catch (_: HealthGraphException) {
                lockedRefused = true
            }
            assertTrue(lockedRefused)
        } finally {
            controller.close()
        }
    }

    @Test
    fun processWideControllerUsesTheAttachedGateAndRefusesWithoutOne() = runBlocking {
        val paths = VaultPaths(tempFolder.newFolder("controller-attached-gate"))
        val controller = VaultController(
            paths = paths,
            keyProtector = InMemoryTestKeyProtector(),
            sessionFactory = { path, _ -> FakeGraphSession(File(path)) },
            requireUnlockGate = true,
        )
        try {
            // No Activity attached a gate yet: refuse rather than open without authentication
            assertFalse(controller.unlockAndOpen())
            assertFalse(controller.state.value.isUnlocked)
            assertFalse(paths.storeFile.exists())

            // The first Activity attaches its gate; a denial keeps the vault sealed
            val firstGate = FakeUnlockGate(nextApprove = false)
            controller.attachUnlockGate(firstGate)
            assertEquals("Test Strong Biometrics Ready", controller.state.value.biometricStatus)
            assertFalse(controller.unlockAndOpen())

            // A recreated Activity (rotation) attaches its own gate before the old one detaches;
            // the late detach of the old gate must not drop the new one
            val secondGate = FakeUnlockGate(nextApprove = true)
            controller.attachUnlockGate(secondGate)
            controller.detachUnlockGate(firstGate)
            assertTrue(controller.unlockAndOpen())
            assertTrue(controller.state.value.isUnlocked)

            // The same controller stays unlocked across the recreation and seals once
            controller.lockAndSeal()
            assertFalse(paths.storeFile.exists())
            assertTrue(paths.sealedFile.exists())

            controller.detachUnlockGate(secondGate)
            assertFalse(controller.unlockAndOpen())
            assertTrue(controller.unlockAndOpen(bypassGate = true))
        } finally {
            controller.close()
        }
    }

    @Test
    fun sealingAfterTheDeviceLocksUsesTheSessionKey() = runBlocking {
        val paths = VaultPaths(tempFolder.newFolder("controller-locked-device"))
        val protector = VersionedTestKeyProtector()
        val controller = VaultController(
            paths = paths,
            keyProtector = protector,
            sessionFactory = { path, _ -> FakeGraphSession(File(path)) },
        )
        try {
            assertTrue(controller.unlockAndOpen(bypassGate = true))
            assertTrue(paths.storeFile.exists())

            // Screen off: the device locks and the Keystore wrapping key becomes unusable
            protector.deviceLocked = true
            controller.lockAndSeal()
            assertNull(controller.state.value.problem)
            assertFalse(controller.state.value.isUnlocked)
            assertFalse(paths.storeFile.exists())
            assertTrue(paths.sealedFile.exists())

            // Unlocking again needs the unlocked device
            assertFalse(controller.unlockAndOpen(bypassGate = true))
            assertFalse(paths.storeFile.exists())
            protector.deviceLocked = false
            assertTrue(controller.unlockAndOpen(bypassGate = true))
            assertTrue(paths.storeFile.exists())
        } finally {
            protector.deviceLocked = false
            controller.close()
        }
    }
}
