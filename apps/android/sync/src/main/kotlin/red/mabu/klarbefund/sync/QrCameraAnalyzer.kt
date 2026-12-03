package red.mabu.klarbefund.sync

import android.graphics.ImageFormat
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.ImageProxy
import com.google.zxing.BarcodeFormat
import com.google.zxing.BinaryBitmap
import com.google.zxing.DecodeHintType
import com.google.zxing.MultiFormatReader
import com.google.zxing.NotFoundException
import com.google.zxing.PlanarYUVLuminanceSource
import com.google.zxing.common.HybridBinarizer
import java.util.EnumMap

/**
 * CameraX `ImageAnalysis.Analyzer` decoding `klarbefund://relate` QR codes offline via ZXing,
 * supporting both light-mode and dark-mode (`ALSO_INVERTED`) QR screens cleanly.
 */
class QrCameraAnalyzer(
    private val onValidPairingLink: (String) -> Unit,
    private val onNonPairingQrSeen: (String) -> Unit = {},
) : ImageAnalysis.Analyzer {

    private val reader = MultiFormatReader().apply {
        val hints = EnumMap<DecodeHintType, Any>(DecodeHintType::class.java).apply {
            put(DecodeHintType.POSSIBLE_FORMATS, listOf(BarcodeFormat.QR_CODE))
            put(DecodeHintType.TRY_HARDER, true)
            put(DecodeHintType.ALSO_INVERTED, true)
        }
        setHints(hints)
    }

    @Volatile
    private var delivered = false

    override fun analyze(image: ImageProxy) {
        try {
            if (delivered) return
            if (image.format != ImageFormat.YUV_420_888 || image.planes.isEmpty()) return

            val yPlane = image.planes[0]
            val width = image.width
            val height = image.height
            val yBytes = extractCompactYPlane(yPlane.buffer, width, height, yPlane.rowStride, yPlane.pixelStride)

            val rawText = decodeQr(yBytes, width, height)
                ?: decodeQr(rotate90Cw(yBytes, width, height), height, width)
                ?: return

            val parsed = runCatching { PairingLink.parse(rawText) }.getOrNull()
            if (parsed != null) {
                delivered = true
                onValidPairingLink(rawText)
            } else {
                onNonPairingQrSeen(rawText)
            }
        } finally {
            image.close()
        }
    }

    internal fun decodeQr(yBytes: ByteArray, width: Int, height: Int): String? {
        val source = PlanarYUVLuminanceSource(yBytes, width, height, 0, 0, width, height, false)
        val bitmap = BinaryBitmap(HybridBinarizer(source))
        return try {
            reader.decodeWithState(bitmap).text
        } catch (_: NotFoundException) {
            null
        } catch (_: Exception) {
            null
        } finally {
            reader.reset()
        }
    }

    private fun extractCompactYPlane(
        buffer: java.nio.ByteBuffer,
        width: Int,
        height: Int,
        rowStride: Int,
        pixelStride: Int,
    ): ByteArray {
        buffer.rewind()
        val out = ByteArray(width * height)
        if (pixelStride == 1 && rowStride == width) {
            buffer.get(out, 0, out.size)
            return out
        }
        val rowBuf = ByteArray(rowStride)
        var dst = 0
        for (y in 0 until height) {
            val remaining = buffer.remaining()
            if (remaining <= 0) break
            val toRead = minOf(rowStride, remaining)
            buffer.get(rowBuf, 0, toRead)
            if (pixelStride == 1) {
                val copyLen = minOf(width, toRead)
                System.arraycopy(rowBuf, 0, out, dst, copyLen)
                dst += width
            } else {
                for (x in 0 until width) {
                    val idx = x * pixelStride
                    out[dst++] = if (idx < toRead) rowBuf[idx] else 0
                }
            }
        }
        return out
    }

    private fun rotate90Cw(src: ByteArray, width: Int, height: Int): ByteArray {
        val out = ByteArray(src.size)
        for (y in 0 until height) {
            val rowOff = y * width
            val dstCol = height - 1 - y
            for (x in 0 until width) {
                out[x * height + dstCol] = src[rowOff + x]
            }
        }
        return out
    }
}
