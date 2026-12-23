package red.mabu.klarbefund.sync

import red.mabu.klarbefund.healthgraph.JsonHelpers
import red.mabu.klarbefund.healthgraph.SkippedItem
import red.mabu.klarbefund.healthgraph.getNonEmptyText
import red.mabu.klarbefund.healthgraph.getObjects
import java.io.IOException
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Socket
import java.net.URL
import java.security.GeneralSecurityException
import java.security.MessageDigest
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import javax.net.ssl.HostnameVerifier
import javax.net.ssl.HttpsURLConnection
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSession
import javax.net.ssl.SSLSocket
import javax.net.ssl.SSLSocketFactory
import javax.net.ssl.X509TrustManager

data class ReceiverStatus(
    val name: String,
    val store: String,
    val observations: Int,
    /** How this phone and the receiver agree their key; null when that could not be read. */
    val keyExchange: KeyExchange? = null,
    /** The receiver proved the token by a sealed answer. */
    val sealed: Boolean = false,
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
 * Trust is the SHA-256 pin of the leaf certificate's DER, as on the iPhone and the Mac: the receiver's
 * self-signed certificate is never rotated, and the Mac bakes its LAN IP into the SANs once, so validity
 * dates and SAN/hostname matching are not checked (they would break pairing without adding identity).
 */
class PinnedReceiverClient(
    private val connectTimeoutMs: Int = 10_000,
    private val readTimeoutMs: Int = 60_000,
) : ReceiverTransport {

    override fun fetchStatus(endpoint: PairingEndpoint): ReceiverStatus {
        val resp = request(endpoint, method = "GET", path = "/v1/status", body = null)
        val map = JsonHelpers.parseObject(resp.body)
        return ReceiverStatus(
            name = map.getNonEmptyText("name") ?: endpoint.name,
            store = map.getNonEmptyText("store") ?: endpoint.store,
            observations = (map["observations"] as? Number)?.toInt() ?: 0,
            // Only information for the person: a receiver that answered must not fail because of it.
            keyExchange = runCatching { probeKeyExchange(endpoint) }.getOrNull(),
            sealed = resp.sealed,
        )
    }

    private fun probeKeyExchange(endpoint: PairingEndpoint): KeyExchange {
        val url = URL(endpoint.normalizedUrl)
        val host = url.host.removeSurrounding("[", "]")
        val port = if (url.port > 0) url.port else url.defaultPort
        val engine = sslContext(hexToBytes(endpoint.fingerprint)).createSSLEngine(host, port)
        modernProtocols(engine.supportedProtocols)?.let { engine.enabledProtocols = it }
        return Socket().use { socket ->
            socket.connect(InetSocketAddress(host, port), connectTimeoutMs)
            socket.soTimeout = connectTimeoutMs
            KeyExchangeProbe.negotiate(engine, socket)
        }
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
            report = reportId,
        )
        val map = JsonHelpers.parseObject(resp.body)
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
        )
        val map = JsonHelpers.parseObject(resp.body)
        val skipped = map.getObjects("skipped").map {
            SkippedItem(it.getNonEmptyText("id"), it.getNonEmptyText("reason") ?: "")
        }
        return WearablesUploadResult(
            stored = (map["stored"] as? Number)?.toInt() ?: 0,
            skipped = skipped,
        )
    }

    private class Reply(val status: Int, val body: ByteArray, val sealed: Boolean)

    /**
     * One request, sealed with the pairing token inside the pinned TLS connection ([SealedExchange]), so
     * neither the token nor a value depends on the certificate alone. Only a receiver from before the
     * seal (404 for the session), and only on a pairing that never sealed, still gets the token itself.
     */
    private fun request(
        endpoint: PairingEndpoint,
        method: String,
        path: String,
        body: ByteArray?,
        report: String = "",
    ): Reply {
        val headers = if (report.isEmpty()) emptyMap() else mapOf("X-Klarbefund-Report" to report)
        val hello = send(endpoint, "GET", SealedExchange.SESSION_PATH, null, emptyMap())
        if (hello.status == 404 && !endpoint.sealed) {
            return send(endpoint, method, path, body, headers + ("Authorization" to "Bearer ${endpoint.token}"))
                .orThrow()
        }
        val session = if (hello.status == 200) {
            runCatching { JsonHelpers.parseObject(hello.body).getNonEmptyText("session") }.getOrNull()
                ?.let(SealedExchange::decode)
        } else {
            null
        }
        val exchange = SealedExchange(endpoint.token, session ?: throw notProven(), method, path, report)
        val reply = send(
            endpoint, method, path, body?.let(exchange::sealRequest),
            headers + (SealedExchange.HEADER to exchange.header),
        )
        if (reply.sealed) {
            val opened = try {
                exchange.openResponse(reply.body, reply.status)
            } catch (ex: GeneralSecurityException) {
                throw notProven(ex)
            }
            return Reply(reply.status, opened, sealed = true).orThrow()
        }
        // Refused before the seal could be opened (an old code, a restart). Never a success.
        if (reply.status in 200..299) throw notProven()
        return reply.orThrow()
    }

    private fun notProven(cause: Throwable? = null) = IOException(
        "The computer did not prove that it knows the pairing code, so nothing readable was sent. " +
            "Update Klarbefund on the computer and scan the code it shows now.",
        cause,
    )

    private fun Reply.orThrow(): Reply {
        if (status !in 200..299) {
            throw ReceiverClientException(status, parseServerError(body) ?: "Receiver returned HTTP $status")
        }
        return this
    }

    private fun send(
        endpoint: PairingEndpoint,
        method: String,
        path: String,
        body: ByteArray?,
        headers: Map<String, String>,
    ): Reply {
        val targetUrl = URL("${endpoint.normalizedUrl}$path")
        val conn = (targetUrl.openConnection() as? HttpsURLConnection)
            ?: throw IOException("Expected HttpsURLConnection for ${endpoint.normalizedUrl}")

        val expectedPin = hexToBytes(endpoint.fingerprint)
        conn.sslSocketFactory = Tls12PlusSocketFactory(sslContext(expectedPin).socketFactory)
        conn.hostnameVerifier = PinnedLeafHostnameVerifier(expectedPin)
        conn.instanceFollowRedirects = false
        conn.useCaches = false
        conn.connectTimeout = connectTimeoutMs
        conn.readTimeout = readTimeoutMs
        conn.requestMethod = method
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

            return Reply(code, payload, sealed = conn.getHeaderField(SealedExchange.HEADER) == "1")
        } finally {
            conn.disconnect()
        }
    }

    /**
     * "TLS", not a version: TLS 1.3 is what carries the hybrid key exchange with ML-KEM
     * (X25519MLKEM768, issue #75). No groups are pinned here, so the platform's Conscrypt offers
     * whatever it supports, including ML-KEM where Android turns it on. [probeKeyExchange] uses the
     * same context, so it sees what the transfer negotiates.
     */
    private fun sslContext(expectedPin: ByteArray): SSLContext =
        SSLContext.getInstance("TLS").apply {
            init(null, arrayOf(PinnedLeafTrustManager(expectedPin)), null)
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
            // No checkValidity(): the pin, not the dates, identifies the receiver (see class doc).
            val eku = leaf.extendedKeyUsage
            if (eku != null && "1.3.6.1.5.5.7.3.1" !in eku) {
                throw CertificateException("Receiver certificate lacks TLS Web Server Authentication EKU")
            }

            val actual = MessageDigest.getInstance("SHA-256").digest(leaf.encoded)
            if (!MessageDigest.isEqual(actual, expectedSha256)) {
                throw CertificateException(
                    "This computer's certificate is not the one in the pairing code, so nothing was sent. " +
                        "If you made a new pairing code on the computer, scan it.",
                )
            }
        }

        override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
    }

    /**
     * Accepts the connection only when the peer leaf matches the pin (compared in constant time).
     * The host name is deliberately not matched against the SANs and there is no fallback to the
     * default verifier: the pin is the identity.
     */
    private class PinnedLeafHostnameVerifier(
        private val expectedSha256: ByteArray,
    ) : HostnameVerifier {
        override fun verify(hostname: String?, session: SSLSession?): Boolean {
            if (session == null) return false
            val cert = runCatching { session.peerCertificates.firstOrNull() }.getOrNull()
                as? X509Certificate ?: return false
            val actual = MessageDigest.getInstance("SHA-256").digest(cert.encoded)
            return MessageDigest.isEqual(actual, expectedSha256)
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
                modernProtocols(socket.supportedProtocols)?.let { socket.enabledProtocols = it }
            }
            return socket
        }
    }

    companion object {
        /** TLS 1.3 first; 1.2 only for receivers that cannot do 1.3. */
        private fun modernProtocols(supported: Array<String>): Array<String>? =
            listOf("TLSv1.3", "TLSv1.2").filter { it in supported }
                .takeIf { it.isNotEmpty() }?.toTypedArray()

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
