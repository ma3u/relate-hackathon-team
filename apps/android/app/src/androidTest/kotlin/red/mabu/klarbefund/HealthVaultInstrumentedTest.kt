package red.mabu.klarbefund

import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import red.mabu.klarbefund.healthgraph.AndroidKeystoreProtector
import red.mabu.klarbefund.healthgraph.VaultController
import red.mabu.klarbefund.healthgraph.VaultPaths
import java.io.File

@RunWith(AndroidJUnit4::class)
class HealthVaultInstrumentedTest {
    @Test
    fun androidKeystoreVaultRoundTripWithRealRelateAndSyntheticFixtures() = runBlocking {
        val ctx = InstrumentationRegistry.getInstrumentation().targetContext
        val vaultDir = File(ctx.cacheDir, "step7-vault-test").apply {
            deleteRecursively()
            mkdirs()
        }
        val paths = VaultPaths(vaultDir)
        val protector = AndroidKeystoreProtector(
            keyAlias = "red.mabu.klarbefund.test.kek.${System.nanoTime()}",
        )

        val controller = VaultController(paths = paths, keyProtector = protector)
        try {
            assertTrue(controller.unlockAndOpen(bypassGate = true))
            assertTrue(controller.state.value.isUnlocked)
            assertTrue(controller.state.value.counts.risks > 0)
            assertTrue(controller.state.value.counts.studies > 0)
            assertTrue(controller.state.value.counts.ranges > 0)

            val fhirFiles = ctx.assets.list("fixtures/fhir")!!.filter { it.endsWith(".json") }.sorted()
            assertEquals(3, fhirFiles.size)
            for (name in fhirFiles) {
                ctx.assets.open("fixtures/fhir/$name").use { stream ->
                    controller.receiveReportJson(stream.readBytes())
                }
            }
            ctx.assets.open("fixtures/apple-health-weekly.json").use { stream ->
                val (_, skipped) = controller.receiveWearablesJson(stream.readBytes())
                assertTrue(skipped.isEmpty())
            }
            // Nothing to import erases nothing: the 16 weekly values below are still there.
            val empty = """{"resourceType":"Bundle","type":"collection","entry":[]}"""
            assertEquals(0, controller.receiveWearablesJson(empty.toByteArray()).first)

            val beforeSeal = controller.state.value.counts
            assertEquals(1, beforeSeal.patients)
            assertEquals(3, beforeSeal.reports)
            assertEquals(16, beforeSeal.weeks)
            assertTrue(beforeSeal.values > 0)
            assertTrue(beforeSeal.measurements > 0)

            // Seal at rest -> plaintext health.rl removed, sealed file present
            controller.lockAndSeal()
            assertFalse(controller.state.value.isUnlocked)
            assertFalse(paths.storeFile.exists())
            assertTrue(paths.sealedFile.exists())
            assertTrue(paths.wrappedKeyFile.exists())

            // Re-open with the same AndroidKeyStore wrapping key and verify persistence
            assertTrue(controller.unlockAndOpen(bypassGate = true))
            val afterReopen = controller.state.value.counts
            assertEquals(beforeSeal.patients, afterReopen.patients)
            assertEquals(beforeSeal.reports, afterReopen.reports)
            assertEquals(beforeSeal.values, afterReopen.values)
            assertEquals(beforeSeal.weeks, afterReopen.weeks)
            assertEquals(beforeSeal.measurements, afterReopen.measurements)
        } finally {
            controller.close()
            vaultDir.deleteRecursively()
        }
    }
}
