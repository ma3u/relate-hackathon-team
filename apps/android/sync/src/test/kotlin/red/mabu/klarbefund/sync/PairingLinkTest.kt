package red.mabu.klarbefund.sync

import com.google.zxing.BarcodeFormat
import com.google.zxing.qrcode.QRCodeWriter
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test

class PairingLinkTest {
    private val validFp = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
    private val validToken = "AbCdEf0123456789_GhIjKlMnOpQrStUvWxYz"

    @Test
    fun parsesAndFormatsValidPairingLinkIncludingPlusAndSpaces() {
        val raw = "klarbefund://relate?url=https%3A%2F%2F192.168.1.42%3A8787" +
            "&token=${PairingLink.escapeUnreserved("tok+en/with_safe-chars_123456")}" +
            "&fp=${validFp.uppercase()}" +
            "&name=Tarun%27s%20PC&store=health.rl"

        val ep = PairingLink.parse(raw)
        assertEquals("https://192.168.1.42:8787", ep.url)
        assertEquals("tok+en/with_safe-chars_123456", ep.token)
        assertEquals(validFp, ep.fingerprint)
        assertEquals("Tarun's PC", ep.name)
        assertEquals("health.rl", ep.store)

        val reparsed = PairingLink.parse(ep.toPairingUri())
        assertEquals(ep, reparsed)
    }

    @Test
    fun validatesPrivateAndLocalHostsStrictly() {
        assertTrue(PairingLink.isAllowedLocalOrPrivateHost("192.168.1.50"))
        assertTrue(PairingLink.isAllowedLocalOrPrivateHost("10.0.2.2"))
        assertTrue(PairingLink.isAllowedLocalOrPrivateHost("172.16.0.1"))
        assertTrue(PairingLink.isAllowedLocalOrPrivateHost("172.31.255.254"))
        assertTrue(PairingLink.isAllowedLocalOrPrivateHost("127.0.0.1"))
        assertTrue(PairingLink.isAllowedLocalOrPrivateHost("169.254.10.5"))
        assertTrue(PairingLink.isAllowedLocalOrPrivateHost("laptop-pc.local"))
        assertTrue(PairingLink.isAllowedLocalOrPrivateHost("[fe80::1]"))
        assertTrue(PairingLink.isAllowedLocalOrPrivateHost("[fd12::1]"))

        // CGNAT 100.64.0.0/10, public IPs, and external domains must be rejected
        assertFalse(PairingLink.isAllowedLocalOrPrivateHost("100.64.0.1"))
        assertFalse(PairingLink.isAllowedLocalOrPrivateHost("172.32.0.1"))
        assertFalse(PairingLink.isAllowedLocalOrPrivateHost("8.8.8.8"))
        assertFalse(PairingLink.isAllowedLocalOrPrivateHost("example.com"))
    }

    @Test
    fun rejectsInsecureOrMalformedLinks() {
        val badLinks = listOf(
            "http://192.168.1.42:8787",
            "klarbefund://other?url=https://192.168.1.42:8787&token=$validToken&fp=$validFp",
            "klarbefund://relate?url=http%3A%2F%2F192.168.1.42%3A8787&token=$validToken&fp=$validFp",
            "klarbefund://relate?url=https%3A%2F%2F8.8.8.8%3A8787&token=$validToken&fp=$validFp",
            "klarbefund://relate?url=https%3A%2F%2F100.64.1.5%3A8787&token=$validToken&fp=$validFp",
            "klarbefund://relate?url=https%3A%2F%2Fuser%3Apass%40192.168.1.42%3A8787&token=$validToken&fp=$validFp",
            "klarbefund://relate?url=https%3A%2F%2F192.168.1.42%3A8787%2Fv1&token=$validToken&fp=$validFp",
            "klarbefund://relate?url=https%3A%2F%2F192.168.1.42%3A8787&token=$validToken&fp=deadbeef",
            "klarbefund://relate?url=https%3A%2F%2F192.168.1.42%3A8787&token=short&fp=$validFp",
            "klarbefund://relate?url=https%3A%2F%2F192.168.1.42%3A8787&token=bad%0Aline_token_1234567890&fp=$validFp",
        )
        for (link in badLinks) {
            try {
                PairingLink.parse(link)
                fail("Expected PairingLinkException for: $link")
            } catch (_: PairingLinkException) {
                // Expected
            }
        }
    }

    @Test
    fun zxingQrAnalyzerDecodesLightAndDarkModePairingQrMatrices() {
        val uri = "klarbefund://relate?url=https%3A%2F%2F192.168.1.42%3A8787" +
            "&token=$validToken&fp=$validFp&name=WindowsPC&store=health.rl"
        val matrix = QRCodeWriter().encode(uri, BarcodeFormat.QR_CODE, 256, 256)
        val analyzer = QrCameraAnalyzer(onValidPairingLink = {})

        val lightY = ByteArray(256 * 256) { i ->
            val x = i % 256
            val y = i / 256
            if (matrix.get(x, y)) 16 else 240.toByte()
        }
        assertEquals(uri, analyzer.decodeQr(lightY, 256, 256))

        // Inverted dark-mode QR matrix (white modules on black background)
        val darkY = ByteArray(256 * 256) { i ->
            val x = i % 256
            val y = i / 256
            if (matrix.get(x, y)) 240.toByte() else 16
        }
        assertEquals(uri, analyzer.decodeQr(darkY, 256, 256))
    }
}
