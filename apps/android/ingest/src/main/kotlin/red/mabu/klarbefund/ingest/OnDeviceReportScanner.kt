package red.mabu.klarbefund.ingest

import android.content.ContentResolver
import android.content.Context
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.ImageDecoder
import android.graphics.Rect
import android.graphics.pdf.PdfRenderer
import android.net.Uri
import android.provider.OpenableColumns
import com.google.android.gms.tasks.Task
import com.google.mlkit.vision.common.InputImage
import com.google.mlkit.vision.text.Text
import com.google.mlkit.vision.text.TextRecognition
import com.google.mlkit.vision.text.TextRecognizer
import com.google.mlkit.vision.text.latin.TextRecognizerOptions
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withContext
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.io.InputStream
import java.util.Locale
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt

sealed class DocumentImportOutcome {
    data class FhirReportJson(val rawJson: ByteArray, val displayTitle: String) : DocumentImportOutcome()
    data class WearablesJson(val rawJson: ByteArray, val displayTitle: String) : DocumentImportOutcome()
    data class OcrDraft(val draft: OcrDraftReport) : DocumentImportOutcome()
}

/**
 * Offline on-device scanner for paper/PDF/image lab reports and JSON bundles.
 * Uses Android's built-in [PdfRenderer] + [ImageDecoder] and bundled offline
 * ML Kit Latin text recognition (no network calls).
 */
class OnDeviceReportScanner(
    private val recognizerProvider: () -> TextRecognizer = {
        TextRecognition.getClient(TextRecognizerOptions.DEFAULT_OPTIONS)
    },
) {
    companion object {
        private const val MAX_PDF_PAGES = 8
        private const val TARGET_LONG_EDGE_PX = 2200
    }

    suspend fun recognizeBitmap(
        bitmap: Bitmap,
        documentTitle: String? = null,
    ): OcrDraftReport = withContext(Dispatchers.Default) {
        val recognizer = recognizerProvider()
        try {
            val lines = recognizePageBitmap(recognizer, bitmap, pageNumber = 1)
            LabReportOcrParser.parseLines(
                lines = lines,
                documentTitle = documentTitle,
                engineLabel = OcrDraftReport.DEFAULT_ENGINE_LABEL,
            )
        } finally {
            recognizer.close()
        }
    }

    suspend fun importUri(context: Context, uri: Uri): DocumentImportOutcome = withContext(Dispatchers.IO) {
        val resolver = context.contentResolver
        val displayName = resolveDisplayName(resolver, uri) ?: "imported-report"
        val mime = resolver.getType(uri)?.lowercase(Locale.ROOT).orEmpty()
        val lowerName = displayName.lowercase(Locale.ROOT)

        if (mime.contains("json") || lowerName.endsWith(".json") || looksLikeJson(resolver, uri)) {
            val bytes = readBytesLimited(resolver.openInputStream(uri))
            return@withContext classifyJsonBundle(bytes, displayName)
        }

        if (mime == "application/pdf" || lowerName.endsWith(".pdf")) {
            val draft = scanPdfUri(resolver, uri, displayName)
            return@withContext DocumentImportOutcome.OcrDraft(draft)
        }

        val source = ImageDecoder.createSource(resolver, uri)
        val bitmap = ImageDecoder.decodeBitmap(source) { decoder, info, _ ->
            decoder.allocator = ImageDecoder.ALLOCATOR_SOFTWARE
            val w = info.size.width
            val h = info.size.height
            val longest = max(w, h)
            if (longest > TARGET_LONG_EDGE_PX && longest > 0) {
                val scale = TARGET_LONG_EDGE_PX.toDouble() / longest.toDouble()
                decoder.setTargetSize(max(1, (w * scale).roundToInt()), max(1, (h * scale).roundToInt()))
            }
        }
        try {
            DocumentImportOutcome.OcrDraft(recognizeBitmap(bitmap, documentTitle = displayName))
        } finally {
            bitmap.recycle()
        }
    }

    internal fun classifyJsonBundle(bytes: ByteArray, displayName: String): DocumentImportOutcome {
        val text = bytes.toString(Charsets.UTF_8)
        val root = JSONObject(text)
        val bundle = root.optJSONObject("bundle") ?: root
        if (bundle.optString("resourceType") != "Bundle") {
            throw IllegalArgumentException("$displayName is not a FHIR R4 Bundle JSON file.")
        }
        val entries = bundle.optJSONArray("entry")
        var hasPatient = false
        if (entries != null) {
            for (i in 0 until entries.length()) {
                val res = entries.optJSONObject(i)?.optJSONObject("resource") ?: continue
                if (res.optString("resourceType") == "Patient") {
                    hasPatient = true
                    break
                }
            }
        }
        return if (hasPatient) {
            DocumentImportOutcome.FhirReportJson(bytes, displayName)
        } else {
            DocumentImportOutcome.WearablesJson(bytes, displayName)
        }
    }

    private suspend fun scanPdfUri(
        resolver: ContentResolver,
        uri: Uri,
        displayName: String,
    ): OcrDraftReport {
        val pfd = resolver.openFileDescriptor(uri, "r")
            ?: throw IllegalStateException("Unable to open PDF descriptor for $displayName")
        val allLines = ArrayList<OcrTextLine>()
        val recognizer = recognizerProvider()
        try {
            pfd.use { descriptor ->
                PdfRenderer(descriptor).use { renderer ->
                    val count = min(renderer.pageCount, MAX_PDF_PAGES)
                    for (pageIndex in 0 until count) {
                        renderer.openPage(pageIndex).use { page ->
                            val scale = max(1.0, min(2.5, TARGET_LONG_EDGE_PX.toDouble() / max(page.width, page.height).toDouble()))
                            val width = max(1, (page.width * scale).roundToInt())
                            val height = max(1, (page.height * scale).roundToInt())
                            val bmp = Bitmap.createBitmap(width, height, Bitmap.Config.ARGB_8888)
                            try {
                                Canvas(bmp).drawColor(Color.WHITE)
                                page.render(bmp, null, null, PdfRenderer.Page.RENDER_MODE_FOR_PRINT)
                                allLines += recognizePageBitmap(recognizer, bmp, pageNumber = pageIndex + 1)
                            } finally {
                                bmp.recycle()
                            }
                        }
                    }
                }
            }
        } finally {
            recognizer.close()
        }
        return LabReportOcrParser.parseLines(
            lines = allLines,
            documentTitle = displayName,
            engineLabel = OcrDraftReport.DEFAULT_ENGINE_LABEL,
        )
    }

    private suspend fun recognizePageBitmap(
        recognizer: TextRecognizer,
        bitmap: Bitmap,
        pageNumber: Int,
    ): List<OcrTextLine> {
        val image = InputImage.fromBitmap(bitmap, 0)
        val result = recognizer.process(image).awaitTask()
        return reconstructTableRows(result, pageNumber, bitmap.width, bitmap.height)
    }

    /**
     * Reassembles multi-column lab printout tables by grouping ML Kit [Text.Line] boxes
     * on the same horizontal row (`|yMid_a - yMid_b| <= 0.55 * avgHeight`) and sorting
     * columns left-to-right separated by two spaces.
     */
    internal fun reconstructTableRows(
        text: Text,
        pageNumber: Int,
        imageWidth: Int,
        imageHeight: Int,
    ): List<OcrTextLine> {
        val rawBoxes = ArrayList<Pair<Text.Line, Rect>>()
        for (block in text.textBlocks) {
            for (line in block.lines) {
                val box = line.boundingBox ?: continue
                if (line.text.isNotBlank()) {
                    rawBoxes.add(line to box)
                }
            }
        }
        if (rawBoxes.isEmpty()) {
            return text.text
                .replace("\r\n", "\n")
                .split('\n')
                .mapNotNull { it.trim().takeIf(String::isNotEmpty) }
                .map { OcrTextLine(it, confidence = 0.85, sourceRegion = null) }
        }

        val sortedByTop = rawBoxes.sortedBy { it.second.centerY() }
        val rows = ArrayList<MutableList<Pair<Text.Line, Rect>>>()
        for (item in sortedByTop) {
            val box = item.second
            val yCenter = box.exactCenterY()
            val matchRow = rows.lastOrNull { row ->
                val rowY = row.map { it.second.exactCenterY() }.average()
                val avgH = row.map { max(1, it.second.height()) }.average()
                abs(yCenter - rowY) <= max(8.0, avgH * 0.6)
            }
            if (matchRow != null) {
                matchRow.add(item)
            } else {
                rows.add(mutableListOf(item))
            }
        }

        val w = max(1, imageWidth).toDouble()
        val h = max(1, imageHeight).toDouble()
        return rows.mapNotNull { row ->
            val ordered = row.sortedBy { it.second.left }
            val joined = ordered.joinToString("  ") { it.first.text.trim() }.trim()
            if (joined.isEmpty()) return@mapNotNull null

            val confidences = ordered.mapNotNull { line ->
                val cs = line.first.elements.map { el -> el.confidence.toDouble() }.filter { it > 0.0 }
                if (cs.isEmpty()) line.first.confidence.toDouble().takeIf { it > 0.0 } else cs.average()
            }
            val avgConfidence = if (confidences.isEmpty()) 0.88 else confidences.average().coerceIn(0.0, 1.0)

            val minX = ordered.minOf { it.second.left }.coerceIn(0, imageWidth)
            val minY = ordered.minOf { it.second.top }.coerceIn(0, imageHeight)
            val maxX = ordered.maxOf { it.second.right }.coerceIn(minX, imageWidth)
            val maxY = ordered.maxOf { it.second.bottom }.coerceIn(minY, imageHeight)
            val region = String.format(
                Locale.ROOT,
                "%d@%.4f,%.4f,%.4f,%.4f",
                pageNumber,
                minX / w,
                minY / h,
                (maxX - minX) / w,
                (maxY - minY) / h,
            )
            OcrTextLine(text = joined, confidence = avgConfidence, sourceRegion = region)
        }
    }

    private fun looksLikeJson(resolver: ContentResolver, uri: Uri): Boolean {
        return try {
            resolver.openInputStream(uri)?.use { stream ->
                val buf = ByteArray(256)
                val n = stream.read(buf)
                if (n <= 0) false else {
                    val head = String(buf, 0, n, Charsets.UTF_8).trimStart()
                    head.startsWith("{")
                }
            } ?: false
        } catch (_: Exception) {
            false
        }
    }

    private fun readBytesLimited(stream: InputStream?, maxBytes: Int = 8 * 1024 * 1024): ByteArray {
        val input = stream ?: throw IllegalStateException("Cannot open input stream")
        return input.use { src ->
            val out = ByteArrayOutputStream()
            val buf = ByteArray(8192)
            var total = 0
            while (true) {
                val n = src.read(buf)
                if (n < 0) break
                total += n
                require(total <= maxBytes) { "Imported file exceeds ${maxBytes / (1024 * 1024)} MiB limit." }
                out.write(buf, 0, n)
            }
            out.toByteArray()
        }
    }

    private fun resolveDisplayName(resolver: ContentResolver, uri: Uri): String? {
        if (uri.scheme == ContentResolver.SCHEME_CONTENT) {
            resolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use { cursor ->
                if (cursor.moveToFirst()) {
                    val idx = cursor.getColumnIndex(OpenableColumns.DISPLAY_NAME)
                    if (idx >= 0) return cursor.getString(idx)
                }
            }
        }
        return uri.lastPathSegment?.substringAfterLast('/')
    }

    private suspend fun <T> Task<T>.awaitTask(): T = suspendCancellableCoroutine { cont ->
        addOnSuccessListener { result ->
            if (cont.isActive) cont.resume(result)
        }
        addOnFailureListener { exc ->
            if (cont.isActive) cont.resumeWithException(exc)
        }
        addOnCanceledListener {
            cont.cancel()
        }
    }
}
