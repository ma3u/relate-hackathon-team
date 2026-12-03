package red.mabu.klarbefund

import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Typeface
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import red.mabu.klarbefund.healthgraph.AndroidKeystoreProtector
import red.mabu.klarbefund.healthgraph.FhirBundleExporter
import red.mabu.klarbefund.healthgraph.FhirParser
import red.mabu.klarbefund.healthgraph.HealthStore
import red.mabu.klarbefund.healthgraph.VaultController
import red.mabu.klarbefund.healthgraph.VaultPaths
import red.mabu.klarbefund.ingest.IntervalValueSample
import red.mabu.klarbefund.ingest.LabReportOcrParser
import red.mabu.klarbefund.ingest.OnDeviceReportScanner
import red.mabu.klarbefund.ingest.TimedValueSample
import red.mabu.klarbefund.ingest.WearableSampleSet
import red.mabu.klarbefund.ingest.WearableWeeklyAggregator
import red.mabu.klarbefund.sync.PairingEndpoint
import red.mabu.klarbefund.sync.PairingStorage
import red.mabu.klarbefund.sync.PinnedReceiverClient
import red.mabu.klarbefund.sync.ReceiverStatus
import red.mabu.klarbefund.sync.ReceiverTransport
import red.mabu.klarbefund.sync.RecordUploadResult
import red.mabu.klarbefund.sync.SyncManager
import red.mabu.klarbefund.sync.WearablesUploadResult
import java.io.File
import java.time.Instant

@RunWith(AndroidJUnit4::class)
class Step10SyncMatrixInstrumentedTest {
    private fun renderHighContrastLabSheet(): Bitmap {
        val bmp = Bitmap.createBitmap(1400, 900, Bitmap.Config.ARGB_8888)
        val canvas = Canvas(bmp)
        canvas.drawColor(Color.WHITE)
        val paint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
            color = Color.BLACK
            textSize = 38f
            typeface = Typeface.MONOSPACE
        }
        var y = 110f
        for (line in listOf(
            "Gemeinschaftspraxis Musterstadt",
            "Befunddatum: 14.10.2026",
            "LDL-Cholesterin    148    mg/dl    < 116",
            "HbA1c              5,8    %        4,0 - 6,0",
            "NT-proBNP          1120   pg/ml    < 125",
        )) {
            canvas.drawText(line, 60f, y, paint)
            y += 95f
        }
        return bmp
    }

    @Test
    fun fullMatrixOcrHealthConnectExportAndSyncRoundTripOrLiveWindowsReceiver() = runBlocking {
        val ctx = InstrumentationRegistry.getInstrumentation().targetContext
        val args = InstrumentationRegistry.getArguments()
        val livePairingLink = args.getString("klarbefund.e2e.pairingLink")

        val root = File(ctx.cacheDir, "step10-matrix-test").apply {
            deleteRecursively()
            mkdirs()
        }
        val paths = VaultPaths(root)
        val protector = AndroidKeystoreProtector(
            keyAlias = "red.mabu.klarbefund.test.matrix.${System.nanoTime()}",
        )
        val controller = VaultController(paths = paths, keyProtector = protector)
        val storage = PairingStorage(paths.pairingDir, protector)
        val bmp = renderHighContrastLabSheet()

        try {
            assertTrue(controller.unlockAndOpen(bypassGate = true))

            // 1. Seed golden synthetic fixtures into encrypted Android Relate vault
            val fhirFiles = ctx.assets.list("fixtures/fhir")!!.filter { it.endsWith(".json") }.sorted()
            for (name in fhirFiles) {
                ctx.assets.open("fixtures/fhir/$name").use { controller.receiveReportJson(it.readBytes()) }
            }
            ctx.assets.open("fixtures/apple-health-weekly.json").use { controller.receiveWearablesJson(it.readBytes()) }

            // 2. Run offline ML Kit OCR -> patient edit -> verify -> persist in Relate vault
            val rawDraft = OnDeviceReportScanner().recognizeBitmap(bmp, documentTitle = "step10-ocr.png")
            assertEquals("2026-10-14", rawDraft.effectiveDate)
            val editedObs = rawDraft.observations.map { obs ->
                if (obs.loincCode == "2089-1") obs.copy(valueText = "146") else obs
            }
            val confirmedBundle = LabReportOcrParser.toFhirBundleJson(
                draft = rawDraft.copy(observations = editedObs),
                patientId = "example-patient",
                verifiedAtIso = "2026-10-14T10:15:00Z",
            )
            controller.receiveReportJson(confirmedBundle)

            // 3. Aggregate synthetic Health Connect wearable samples & import into Relate vault
            val t = Instant.parse("2026-10-14T08:00:00Z")
            val hcBundle = WearableWeeklyAggregator.buildFhirBundleJson(
                WearableSampleSet(
                    restingHeartRateBpm = listOf(TimedValueSample(t, 55.0)),
                    steps = listOf(IntervalValueSample(t, t.plusSeconds(3600), 9250.0)),
                    bodyWeightKg = listOf(TimedValueSample(t, 79.0)),
                ),
            )
            val (hcStored, hcSkipped) = controller.receiveWearablesJson(hcBundle)
            assertTrue(hcSkipped.isEmpty())
            assertEquals(3, hcStored)

            // 4. Verify exported FHIR bundles re-parse identically
            val exportedReports = controller.withUnlockedStore { store: HealthStore ->
                FhirBundleExporter.exportAllReports(store)
            }
            assertEquals(4, exportedReports.size)
            for (exported in exportedReports) {
                val reparsed = FhirParser.parseBundle(FhirParser.loadBundle(exported.jsonBytes), exported.reportId)
                assertTrue(reparsed.observations.isNotEmpty())
            }
            val exportedWear = controller.withUnlockedStore { store: HealthStore ->
                FhirBundleExporter.exportWearables(store)!!
            }
            val (_, reparsedWearSkipped) = FhirParser.parseWearables(
                FhirParser.loadBundle(exportedWear.jsonBytes),
                "example-patient",
            )
            assertTrue(reparsedWearSkipped.isEmpty())

            // 5. Sync: live Windows KestrelReceiverServer over 10.0.2.2 when instrumentation arg is provided,
            // or self-contained pinned-contract ReceiverTransport when running standalone.
            if (!livePairingLink.isNullOrBlank()) {
                val syncManager = SyncManager(controller, storage, PinnedReceiverClient())
                val status = syncManager.pairWithLink(livePairingLink)
                assertTrue(status.name.isNotBlank())

                val firstSync = syncManager.syncNow()
                assertEquals(4, firstSync.reportsSent)
                assertTrue(firstSync.observationsSent >= 24)
                assertEquals(3, firstSync.wearableWeeksSent)

                val secondSync = syncManager.syncNow()
                assertEquals(0, secondSync.reportsSent)
                assertEquals(4, secondSync.reportsSkippedUnchanged)
                assertTrue(secondSync.wearableSkippedUnchanged)
            } else {
                val seenReports = HashMap<String, Int>()
                var seenWearRows = 0
                val contractTransport = object : ReceiverTransport {
                    override fun fetchStatus(endpoint: PairingEndpoint) =
                        ReceiverStatus("Step10MatrixReceiver", "health.rl", seenReports.values.sum() + seenWearRows)

                    override fun pushRecord(endpoint: PairingEndpoint, reportId: String, fhirBundleJson: ByteArray): RecordUploadResult {
                        val parsed = FhirParser.parseBundle(FhirParser.loadBundle(fhirBundleJson), reportId)
                        seenReports[reportId] = parsed.observations.size
                        return RecordUploadResult(parsed.observations.size, parsed.unmapped, parsed.hubReady)
                    }

                    override fun pushWearables(endpoint: PairingEndpoint, wearablesBundleJson: ByteArray): WearablesUploadResult {
                        val (rows, skipped) = FhirParser.parseWearables(FhirParser.loadBundle(wearablesBundleJson), "example-patient")
                        assertTrue(skipped.isEmpty())
                        seenWearRows = rows.size
                        return WearablesUploadResult(rows.size, skipped)
                    }
                }
                val syncManager = SyncManager(controller, storage, contractTransport)
                val link = "klarbefund://relate?url=https%3A%2F%2F192.168.1.42%3A8787" +
                    "&token=Step10MatrixBearerToken_123456789" +
                    "&fp=0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef" +
                    "&name=WindowsMatrix&store=health.rl"

                syncManager.pairWithLink(link)
                val firstSync = syncManager.syncNow()
                assertEquals(4, firstSync.reportsSent)
                assertEquals(3, firstSync.wearableWeeksSent)

                val secondSync = syncManager.syncNow()
                assertEquals(0, secondSync.reportsSent)
                assertEquals(4, secondSync.reportsSkippedUnchanged)
                assertTrue(secondSync.wearableSkippedUnchanged)

                syncManager.forgetTarget()
                assertFalse(File(paths.pairingDir, "pairing.enc").exists())
            }
        } finally {
            bmp.recycle()
            controller.close()
            root.deleteRecursively()
        }
    }
}
