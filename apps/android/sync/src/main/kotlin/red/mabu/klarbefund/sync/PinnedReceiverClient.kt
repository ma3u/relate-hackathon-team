package red.mabu.klarbefund.sync

import red.mabu.klarbefund.healthgraph.JsonHelpers
import red.mabu.klarbefund.healthgraph.SkippedItem
import red.mabu.klarbefund.healthgraph.getNonEmptyText
import red.mabu.klarbefund.healthgraph.getObjects
import java.io.IOException
import java.net.InetAddress
import java.net.Socket
import java.net.URL
import java.security.MessageDigest
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import javax.net.ssl.HostnameVerifier
import javax.net.ssl.HttpsURLConnection
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLPeerUnverifiedException
import javax.net.ssl.SSLSession
import javax.net.ssl.SSLSocket
import javax.net.ssl.SSLSocketFactory
import javax.net.ssl.X509TrustManager

data class ReceiverStatus(
    val name: String,
    val store: String,
    val observations: Int,
)

data class RecordUploadResult(
    val stored: Int,
    val skipped: List<SkippedItem>,
    val hubReady: Int,
)

data class WearablesUploadResult(
    val stored: Int,
    val skipped: List<SkippedItem>,
)

class ReceiverClientException(
    val statusCode: Int,
    message: String,
    cause: Throwable? = null,
) : IOException(message, cause)

interface ReceiverTransport {
    fun fetchStatus(endpoint: PairingEndpoint): ReceiverStatus
    fun pushRecord(endpoint: PairingEndpoint, reportId: String, fhirBundleJson: ByteArray): RecordUploadResult
    fun pushWearables(endpoint: PairingEndpoint, wearablesBundleJson: ByteArray): WearablesUploadResult
}

/**
 * Pinned-TLS 1.2+ client talking to Windows/Mac Klarbefund receivers over private Wi-Fi/USB/emulator LAN.
 * Enforces leaf X.509 DER SHA-256 pinning, certificate validity dates, serverAuth EKU, and strict SAN checks.
 */
class PinnedReceiverClient(
    private val connectTimeoutMs: Int = 10_000,
    private val readTimeoutMs: Int = 60_000,
) : ReceiverTransport {

    override fun fetchStatus(endpoint: PairingEndpoint): ReceiverStatus {
        val resp = request(endpoint, method = "GET", path = "/v1/status", body = null, headers = emptyMap())
        val map = JsonHelpers.parseObject(resp)
        return ReceiverStatus(
            name = map.getNonEmptyText("name") ?: endpoint.name,
            store = map.getNonEmptyText("store") ?: endpoint.store,
            observations = (map["observations"] as? Number)?.toInt() ?: 0,
        )
    }

    override fun pushRecord(
        endpoint: PairingEndpoint,
        reportId: String,
        fhirBundleJson: ByteArray,
    ): RecordUploadResult {
        val resp = request(
            endpoint = endpoint,
            method = "POST",
            path = "/v1/record",
            body = fhirBundleJson,
            headers = mapOf("X-Klarbefund-Report" to reportId),
        )
        val map = JsonHelpers.parseObject(resp)
        val skipped = map.getObjects("skipped").map {
            SkippedItem(it.getNonEmptyText("id"), it.getNonEmptyText("reason") ?: "")
        }
        return RecordUploadResult(
            stored = (map["stored"] as? Number)?.toInt() ?: 0,
            skipped = skipped,
            hubReady = (map["hubReady"] as? Number)?.toInt() ?: 0,
        )
    }

    override fun pushWearables(
        endpoint: PairingEndpoint,
        wearablesBundleJson: ByteArray,
    ): WearablesUploadResult {
        val resp = request(
            endpoint = endpoint,
            method = "POST",
            path = "/v1/wearables",
            body = wearablesBundleJson,
            headers = emptyMap(),
        )
        val map = JsonHelpers.parseObject(resp)
        val skipped = map.getObjects("skipped").map {
            SkippedItem(it.getNonEmptyText("id"), it.getNonEmptyText("reason") ?: "")
        }
        return WearablesUploadResult(
            stored = (map["stored"] as? Number)?.toInt() ?: 0,
            skipped = skipped,
        )
    }

    private fun request(
        endpoint: PairingEndpoint,
        method: String,
        path: String,
        body: ByteArray?,
        headers: Map<String, String>,
    ): ByteArray {
        val targetUrl = URL("${endpoint.normalizedUrl}$path")
        val conn = (targetUrl.openConnection() as? HttpsURLConnection)
            ?: throw IOException("Expected HttpsURLConnection for ${endpoint.normalizedUrl}")

        val expectedPin = hexToBytes(endpoint.fingerprint)
        val trustManager = PinnedLeafTrustManager(expectedPin)
        val sslContext = SSLContext.getInstance("TLSv1.2").apply {
            init(null, arrayOf(trustManager), null)
        }

        conn.sslSocketFactory = Tls12PlusSocketFactory(sslContext.socketFactory)
        conn.hostnameVerifier = PinnedSanHostnameVerifier(expectedPin)
        conn.instanceFollowRedirects = false
        conn.useCaches = false
        conn.connectTimeout = connectTimeoutMs
        conn.readTimeout = readTimeoutMs
        conn.requestMethod = method
        conn.setRequestProperty("Authorization", "Bearer ${endpoint.token}")
        conn.setRequestProperty("Accept", "application/json")
        headers.forEach { (k, v) -> conn.setRequestProperty(k, v) }

        try {
            if (body != null) {
                conn.doOutput = true
                conn.setFixedLengthStreamingMode(body.size)
                conn.setRequestProperty("Content-Type", "application/json; charset=utf-8")
                conn.outputStream.use { it.write(body) }
            }

            val code = conn.responseCode
            val stream = if (code in 200..299) conn.inputStream else (conn.errorStream ?: conn.inputStream)
            val payload = stream?.use { it.readBytes() } ?: ByteArray(0)

            if (code !in 200..299) {
                val errMsg = parseServerError(payload) ?: "Receiver returned HTTP $code"
                throw ReceiverClientException(code, errMsg)
            }
            return payload
        } finally {
            conn.disconnect()
        }
    }

    private fun parseServerError(payload: ByteArray): String? {
        if (payload.isEmpty()) return null
        return runCatching {
            JsonHelpers.parseObject(payload).getNonEmptyText("error")
        }.getOrNull()
    }

    private class PinnedLeafTrustManager(
        private val expectedSha256: ByteArray,
    ) : X509TrustManager {
        override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) {
            throw CertificateException("Client certificates are not supported")
        }

        override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {
            if (chain.isNullOrEmpty()) {
                throw CertificateException("Receiver presented an empty certificate chain")
            }
            val leaf = chain[0]
            leaf.checkValidity()

            val eku = leaf.extendedKeyUsage
            if (eku != null && "1.3.6.1.5.5.7.3.1" !in eku) {
                throw CertificateException("Receiver certificate lacks TLS Web Server Authentication EKU")
            }

            val actual = MessageDigest.getInstance("SHA-256").digest(leaf.encoded)
            if (!MessageDigest.isEqual(actual, expectedSha256)) {
                throw CertificateException("Pinned TLS fingerprint mismatch (possible MITM or rotated certificate)")
            }
        }

        override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
    }

    private class PinnedSanHostnameVerifier(
        private val expectedSha256: ByteArray,
    ) : HostnameVerifier {
        override fun verify(hostname: String?, session: SSLSession?): Boolean {
            if (hostname.isNullOrBlank() || session == null) return false
            val cert = session.peerCertificates.firstOrNull() as? X509Certificate ?: return false
            val actual = MessageDigest.getInstance("SHA-256").digest(cert.encoded)
            if (!MessageDigest.isEqual(actual, expectedSha256)) {
                return false
            }

            val normalizedHost = hostname.trim().trim('[', ']')
            val sans = runCatching { cert.subjectAlternativeNames }.getOrNull().orEmpty()
            var hasLoopbackIpSan = false

            for (entry in sans) {
                if (entry.size < 2) continue
                val type = (entry[0] as? Number)?.toInt() ?: continue
                val value = entry[1]?.toString()?.trim() ?: continue
                if (type == 7) { // IP address SAN
                    if (value == "127.0.0.1") hasLoopbackIpSan = true
                    if (ipMatches(normalizedHost, value)) return true
                } else if (type == 2) { // DNS name SAN
                    if (dnsMatches(normalizedHost, value)) return true
                }
            }

            // Allow Android Emulator host gateway alias ONLY onto a cert pinned by 256-bit SHA-256
            // that explicitly carries 127.0.0.1 in its SANs.
            if (normalizedHost == "10.0.2.2" && hasLoopbackIpSan) {
                return true
            }

            throw SSLPeerUnverifiedException("Certificate SANs do not include '$normalizedHost'")
        }

        private fun ipMatches(host: String, sanIp: String): Boolean {
            if (host.equals(sanIp, ignoreCase = true)) return true
            return runCatching {
                InetAddress.getByName(host) == InetAddress.getByName(sanIp)
            }.getOrDefault(false)
        }

        private fun dnsMatches(host: String, sanDns: String): Boolean {
            if (host.equals(sanDns, ignoreCase = true)) return true
            if (sanDns.startsWith("*.")) {
                val suffix = sanDns.substring(1) // ".example"
                return host.endsWith(suffix, ignoreCase = true) &&
                    host.count { it == '.' } == sanDns.count { it == '.' }
            }
            return false
        }
    }

    private class Tls12PlusSocketFactory(
        private val delegate: SSLSocketFactory,
    ) : SSLSocketFactory() {
        override fun getDefaultCipherSuites(): Array<String> = delegate.defaultCipherSuites
        override fun getSupportedCipherSuites(): Array<String> = delegate.supportedCipherSuites

        override fun createSocket(s: Socket?, host: String?, port: Int, autoClose: Boolean): Socket =
            harden(delegate.createSocket(s, host, port, autoClose))

        override fun createSocket(host: String?, port: Int): Socket =
            harden(delegate.createSocket(host, port))

        override fun createSocket(host: String?, port: Int, localHost: InetAddress?, localPort: Int): Socket =
            harden(delegate.createSocket(host, port, localHost, localPort))

        override fun createSocket(host: InetAddress?, port: Int): Socket =
            harden(delegate.createSocket(host, port))

        override fun createSocket(address: InetAddress?, port: Int, localAddress: InetAddress?, localPort: Int): Socket =
            harden(delegate.createSocket(address, port, localAddress, localPort))

        private fun harden(socket: Socket): Socket {
            if (socket is SSLSocket) {
                val modern = socket.supportedProtocols.filter { it == "TLSv1.3" || it == "TLSv1.2" }
                if (modern.isNotEmpty()) {
                    socket.enabledProtocols = modern.toTypedArray()
                }
            }
            return socket
        }
    }

    companion object {
        private fun hexToBytes(hex: String): ByteArray {
            require(hex.length == 64) { "Expected 64 hex characters for SHA-256 fingerprint" }
            return ByteArray(32) { i ->
                val hi = Character.digit(hex[i * 2], 16)
                val lo = Character.digit(hex[i * 2 + 1], 16)
                ((hi shl 4) or lo).toByte()
            }
        }
    }
}
