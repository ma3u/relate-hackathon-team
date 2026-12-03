package red.mabu.klarbefund

import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import red.mabu.klarbefund.healthgraph.AndroidKeystoreProtector
import red.mabu.klarbefund.healthgraph.FhirParser
import red.mabu.klarbefund.healthgraph.VaultController
import red.mabu.klarbefund.healthgraph.VaultPaths
import red.mabu.klarbefund.sync.PairingEndpoint
import red.mabu.klarbefund.sync.PairingStorage
import red.mabu.klarbefund.sync.ReceiverStatus
import red.mabu.klarbefund.sync.ReceiverTransport
import red.mabu.klarbefund.sync.RecordUploadResult
import red.mabu.klarbefund.sync.SyncManager
import red.mabu.klarbefund.sync.WearablesUploadResult
import java.io.File

@RunWith(AndroidJUnit4::class)
class SyncInstrumentedTest {
    @Test
    fun androidVaultExportEncryptedPairingAndSyncDeltaWorkWithRealRelate() = runBlocking {
        val ctx = InstrumentationRegistry.getInstrumentation().targetContext
        val root = File(ctx.cacheDir, "step8-sync-test").apply {
            deleteRecursively()
            mkdirs()
        }
        val paths = VaultPaths(root)
        val protector = AndroidKeystoreProtector(
            keyAlias = "red.mabu.klarbefund.test.sync.${System.nanoTime()}",
        )
        val controller = VaultController(paths = paths, keyProtector = protector)
        val storage = PairingStorage(paths.pairingDir, protector)

        val receivedReports = ArrayList<String>()
        var wearableBatchCount = 0
        val loopbackTransport = object : ReceiverTransport {
            override fun fetchStatus(endpoint: PairingEndpoint) =
                ReceiverStatus("WindowsTestReceiver", "health.rl", receivedReports.size * 7 + wearableBatchCount * 16)

            override fun pushRecord(endpoint: PairingEndpoint, reportId: String, fhirBundleJson: ByteArray): RecordUploadResult {
                val parsed = FhirParser.parseBundle(FhirParser.loadBundle(fhirBundleJson), reportId)
                receivedReports.add(parsed.reportId)
                return RecordUploadResult(parsed.observations.size, parsed.unmapped, parsed.hubReady)
            }

            override fun pushWearables(endpoint: PairingEndpoint, wearablesBundleJson: ByteArray): WearablesUploadResult {
                val (rows, skipped) = FhirParser.parseWearables(FhirParser.loadBundle(wearablesBundleJson), "example-patient")
                assertTrue(skipped.isEmpty())
                wearableBatchCount++
                return WearablesUploadResult(rows.size, skipped)
            }
        }

        try {
            assertTrue(controller.unlockAndOpen(bypassGate = true))
            val fhirFiles = ctx.assets.list("fixtures/fhir")!!.filter { it.endsWith(".json") }.sorted()
            for (name in fhirFiles) {
                ctx.assets.open("fixtures/fhir/$name").use { controller.receiveReportJson(it.readBytes()) }
            }
            ctx.assets.open("fixtures/apple-health-weekly.json").use { controller.receiveWearablesJson(it.readBytes()) }

            val syncManager = SyncManager(controller, storage, loopbackTransport)
            val link = "klarbefund://relate?url=https%3A%2F%2F192.168.1.42%3A8787" +
                "&token=StrongSyncTestBearerToken_123456" +
                "&fp=0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef" +
                "&name=WindowsPC&store=health.rl"

            val status = syncManager.pairWithLink(link)
            assertEquals("WindowsTestReceiver", status.name)
            assertTrue(File(paths.pairingDir, "pairing.enc").exists())

            val firstSync = syncManager.syncNow()
            assertEquals(3, firstSync.reportsSent)
            assertEquals(21, firstSync.observationsSent)
            assertEquals(16, firstSync.wearableWeeksSent)

            val secondSync = syncManager.syncNow()
            assertEquals(0, secondSync.reportsSent)
            assertEquals(3, secondSync.reportsSkippedUnchanged)
            assertTrue(secondSync.wearableSkippedUnchanged)

            val reloaded = PairingStorage(paths.pairingDir, protector).load()
            assertNotNull(reloaded)
            assertEquals(3, reloaded!!.sentReportHashes.size)

            syncManager.forgetTarget()
            assertFalse(File(paths.pairingDir, "pairing.enc").exists())
        } finally {
            controller.close()
            root.deleteRecursively()
        }
    }
}
