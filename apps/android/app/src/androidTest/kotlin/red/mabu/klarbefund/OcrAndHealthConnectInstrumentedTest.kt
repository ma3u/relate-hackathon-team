package red.mabu.klarbefund

import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Typeface
import android.graphics.pdf.PdfDocument
import android.net.Uri
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import red.mabu.klarbefund.healthgraph.AndroidKeystoreProtector
import red.mabu.klarbefund.healthgraph.VaultController
import red.mabu.klarbefund.healthgraph.VaultPaths
import red.mabu.klarbefund.ingest.DocumentImportOutcome
import red.mabu.klarbefund.ingest.HealthConnectAvailability
import red.mabu.klarbefund.ingest.HealthConnectReader
import red.mabu.klarbefund.ingest.IntervalValueSample
import red.mabu.klarbefund.ingest.LabReportOcrParser
import red.mabu.klarbefund.ingest.OnDeviceReportScanner
import red.mabu.klarbefund.ingest.SleepIntervalSample
import red.mabu.klarbefund.ingest.TimedValueSample
import red.mabu.klarbefund.ingest.WearableSampleSet
import red.mabu.klarbefund.ingest.WearableWeeklyAggregator
import java.io.File
import java.time.Instant

@RunWith(AndroidJUnit4::class)
class OcrAndHealthConnectInstrumentedTest {
    private fun drawSyntheticLabBitmap(): Bitmap {
        val width = 1400
        val height = 1000
        val bmp = Bitmap.createBitmap(width, height, Bitmap.Config.ARGB_8888)
        val canvas = Canvas(bmp)
        canvas.drawColor(Color.WHITE)

        val paint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
            color = Color.BLACK
            textSize = 38f
            typeface = Typeface.MONOSPACE
        }
        val lines = listOf(
            "Gemeinschaftspraxis Musterstadt",
            "Befunddatum: 04.09.2026",
            "LDL-Cholesterin    141    mg/dl    < 116",
            "HbA1c              5,4    %        4,0 - 6,0",
            "NT-proBNP          1240   pg/ml    < 125",
            "Ferritin           <10    ug/l     30 - 400",
            "CRP                0,31   mg/dl    unter 0,5",
        )
        var y = 110f
        for (line in lines) {
            canvas.drawText(line, 60f, y, paint)
            y += 95f
        }
        return bmp
    }

    @Test
    fun offlineMlKitOcrParsesSyntheticLabImageAndPersistsIntoEncryptedRelateVault() = runBlocking {
        val ctx = InstrumentationRegistry.getInstrumentation().targetContext
        val root = File(ctx.cacheDir, "step9-ocr-test").apply {
            deleteRecursively()
            mkdirs()
        }
        val paths = VaultPaths(root)
        val protector = AndroidKeystoreProtector(
            keyAlias = "red.mabu.klarbefund.test.ocr.${System.nanoTime()}",
        )
        val controller = VaultController(paths = paths, keyProtector = protector)
        val scanner = OnDeviceReportScanner()
        val bmp = drawSyntheticLabBitmap()

        try {
            val draft = scanner.recognizeBitmap(bmp, documentTitle = "praxis-muster-scan.png")
            assertEquals("2026-09-04", draft.effectiveDate)
            assertTrue(
                "Expected ML Kit OCR to extract >= 3 coded lab observations, got: ${draft.observations}",
                draft.observations.count { it.isMapped } >= 3,
            )

            val jsonBytes = LabReportOcrParser.toFhirBundleJson(
                draft = draft,
                patientId = "example-patient",
                verifiedAtIso = "2026-09-05T08:01:00Z",
            )
            assertTrue(controller.unlockAndOpen(bypassGate = true))
            val parsed = controller.receiveReportJson(jsonBytes)
            assertEquals(draft.observations.size, parsed.observations.size)
            assertEquals(1, controller.state.value.counts.reports)
            assertTrue(controller.state.value.counts.values >= 3)

            controller.lockAndSeal()
            org.junit.Assert.assertFalse(controller.state.value.isUnlocked)
            val reopen = VaultController(paths = paths, keyProtector = protector)
            try {
                assertTrue(reopen.unlockAndOpen(bypassGate = true))
                assertEquals(1, reopen.state.value.counts.reports)
                assertTrue(reopen.state.value.counts.values >= 3)
            } finally {
                reopen.close()
            }
        } finally {
            bmp.recycle()
            controller.close()
            root.deleteRecursively()
        }
    }

    @Test
    fun pdfRendererOcrAndHealthConnectWearableAggregationWorkOnAndroid15() = runBlocking {
        val ctx = InstrumentationRegistry.getInstrumentation().targetContext
        val root = File(ctx.cacheDir, "step9-pdf-hc-test").apply {
            deleteRecursively()
            mkdirs()
        }
        val pdfFile = File(root, "synthetic-report.pdf")
        val doc = PdfDocument()
        val page = doc.startPage(PdfDocument.PageInfo.Builder(1200, 900, 1).create())
        val paint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
            color = Color.BLACK
            textSize = 34f
            typeface = Typeface.MONOSPACE
        }
        var y = 100f
        for (line in listOf(
            "Labor Beispielstadt",
            "Datum: 2026-06-10",
            "LDL-Cholesterin   134   mg/dl   < 116",
            "HbA1c             5,5   %       4,0 - 6,0",
        )) {
            page.canvas.drawText(line, 60f, y, paint)
            y += 90f
        }
        doc.finishPage(page)
        pdfFile.outputStream().use { doc.writeTo(it) }
        doc.close()

        val protector = AndroidKeystoreProtector(
            keyAlias = "red.mabu.klarbefund.test.hc.${System.nanoTime()}",
        )
        val controller = VaultController(paths = VaultPaths(root), keyProtector = protector)
        try {
            val outcome = OnDeviceReportScanner().importUri(ctx, Uri.fromFile(pdfFile))
            assertTrue(outcome is DocumentImportOutcome.OcrDraft)
            val draft = (outcome as DocumentImportOutcome.OcrDraft).draft
            assertEquals("2026-06-10", draft.effectiveDate)
            assertTrue(
                "Expected PDF OCR to extract >= 1 coded row, got: ${draft.observations}",
                draft.observations.any { it.isMapped },
            )

            // Verify Health Connect system availability on Android 15 emulator
            assertEquals(HealthConnectAvailability.AVAILABLE, HealthConnectReader.getAvailability(ctx))
            val hcStatus = HealthConnectReader.getStatus(ctx)
            assertEquals(HealthConnectReader.READ_PERMISSIONS.size, hcStatus.totalPermissions)

            // Verify wearable aggregator round-trips into encrypted Relate vault
            val t = Instant.parse("2026-09-01T08:00:00Z")
            val wearableBundle = WearableWeeklyAggregator.buildFhirBundleJson(
                WearableSampleSet(
                    restingHeartRateBpm = listOf(TimedValueSample(t, 57.0)),
                    steps = listOf(IntervalValueSample(t, t.plusSeconds(3600), 8200.0)),
                    bodyWeightKg = listOf(TimedValueSample(t, 79.5)),
                    sleepSessions = listOf(
                        SleepIntervalSample(
                            start = Instant.parse("2026-08-31T22:30:00Z"),
                            end = Instant.parse("2026-09-01T06:00:00Z"),
                            totalMinutes = 450.0,
                        ),
                    ),
                ),
            )
            assertTrue(controller.unlockAndOpen(bypassGate = true))
            val (stored, skipped) = controller.receiveWearablesJson(wearableBundle)
            assertTrue(skipped.isEmpty())
            assertEquals(4, stored)
            assertEquals(4, controller.state.value.counts.weeks)
        } finally {
            controller.close()
            root.deleteRecursively()
        }
    }
}
