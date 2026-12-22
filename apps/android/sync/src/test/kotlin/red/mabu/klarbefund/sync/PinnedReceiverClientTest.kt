package red.mabu.klarbefund.sync

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.BufferedInputStream
import java.io.ByteArrayOutputStream
import java.io.File
import java.net.InetAddress
import java.security.KeyStore
import java.security.MessageDigest
import java.security.cert.X509Certificate
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean
import javax.net.ssl.KeyManagerFactory
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLException
import javax.net.ssl.SSLServerSocket
import javax.net.ssl.SSLSocket

class PinnedReceiverClientTest {
    @get:Rule
    val tempFolder = TemporaryFolder()

    private data class EphemeralTlsServer(
        val port: Int,
        val fingerprintHex: String,
        val closeServer: () -> Unit,
    )

    private fun startTlsServer(
        sanExt: String,
        expectedToken: String,
        startDate: String? = null,
        responder: (method: String, path: String, headers: Map<String, String>, body: ByteArray) -> Pair<Int, String>,
    ): EphemeralTlsServer {
        val ksFile = tempFolder.newFile("test-receiver-${System.nanoTime()}.p12").apply { delete() }
        val pass = "testpass123"
        val keytool = File(System.getProperty("java.home"), "bin/keytool" +
            if ((System.getProperty("os.name") ?: "").lowercase().contains("win")) ".exe" else "")

        val validityArgs = if (startDate != null) {
            listOf("-startdate", startDate, "-validity", "10")
        } else {
            listOf("-validity", "10")
        }
        val keytoolArgs = listOf(
            keytool.absolutePath,
            "-genkeypair",
            "-alias", "receiver",
            "-keyalg", "EC",
            "-groupname", "secp384r1",
            "-sigalg", "SHA384withECDSA",
            "-dname", "CN=Relate Health Graph (local)",
            "-ext", "BC=ca:false",
            "-ext", "KU=digitalSignature,keyEncipherment",
            "-ext", "EKU=serverAuth",
            "-ext", sanExt,
        ) + validityArgs + listOf(
            "-storetype", "PKCS12",
            "-keystore", ksFile.absolutePath,
            "-storepass", pass,
            "-keypass", pass,
        )
        val proc = ProcessBuilder(keytoolArgs).redirectErrorStream(true).start()
        val out = proc.inputStream.bufferedReader().readText()
        require(proc.waitFor() == 0) { "keytool failed: $out" }

        val ks = KeyStore.getInstance("PKCS12")
        ksFile.inputStream().use { ks.load(it, pass.toCharArray()) }
        val cert = ks.getCertificate("receiver") as X509Certificate
        val fp = MessageDigest.getInstance("SHA-256").digest(cert.encoded)
            .joinToString("") { "%02x".format(it) }

        val kmf = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm()).apply {
            init(ks, pass.toCharArray())
        }
        val sslCtx = SSLContext.getInstance("TLSv1.2").apply {
            init(kmf.keyManagers, null, null)
        }
        val serverSocket = sslCtx.serverSocketFactory
            .createServerSocket(0, 16, InetAddress.getByName("127.0.0.1")) as SSLServerSocket
        serverSocket.enabledProtocols = arrayOf("TLSv1.2")

        val pool = Executors.newCachedThreadPool()
        val running = AtomicBoolean(true)
        pool.execute {
            while (running.get()) {
                val sock = runCatching { serverSocket.accept() as SSLSocket }.getOrNull() ?: break
                pool.execute {
                    sock.use { s ->
                        runCatching {
                            s.startHandshake()
                            handleHttp(s, expectedToken, responder)
                        }
                    }
                }
            }
        }

        return EphemeralTlsServer(serverSocket.localPort, fp) {
            running.set(false)
            runCatching { serverSocket.close() }
            pool.shutdownNow()
        }
    }

    private fun handleHttp(
        sock: SSLSocket,
        expectedToken: String,
        responder: (String, String, Map<String, String>, ByteArray) -> Pair<Int, String>,
    ) {
        val input = BufferedInputStream(sock.inputStream)
        val headerBytes = ByteArrayOutputStream()
        var state = 0
        while (true) {
            val b = input.read()
            if (b < 0) return
            headerBytes.write(b)
            state = when (state) {
                0 -> if (b == '\r'.code) 1 else 0
                1 -> if (b == '\n'.code) 2 else 0
                2 -> if (b == '\r'.code) 3 else 0
                3 -> if (b == '\n'.code) 4 else 0
                else -> 0
            }
            if (state == 4) break
        }
        val lines = headerBytes.toString(Charsets.UTF_8.name()).split("\r\n")
        val parts = lines[0].split(" ")
        val method = parts[0]
        val path = parts[1]
        val headers = LinkedHashMap<String, String>()
        for (line in lines.drop(1)) {
            val idx = line.indexOf(':')
            if (idx > 0) {
                headers[line.substring(0, idx).trim().lowercase()] = line.substring(idx + 1).trim()
            }
        }
        val len = headers["content-length"]?.toIntOrNull() ?: 0
        val body = ByteArray(len)
        var off = 0
        while (off < len) {
            val n = input.read(body, off, len - off)
            if (n < 0) break
            off += n
        }

        val (status, respJson) = if (headers["authorization"] != "Bearer $expectedToken") {
            401 to """{"error":"scan the QR code again"}"""
        } else {
            responder(method, path, headers, body)
        }
        val respBytes = respJson.toByteArray(Charsets.UTF_8)
        val head = "HTTP/1.1 $status OK\r\nContent-Type: application/json\r\nContent-Length: ${respBytes.size}\r\nConnection: close\r\n\r\n"
        sock.outputStream.write(head.toByteArray(Charsets.US_ASCII))
        sock.outputStream.write(respBytes)
        sock.outputStream.flush()
    }

    @Test
    fun pinnedTlsSucceedsOnPinAndRejectsPinMismatchAndBadToken() {
        val token = "SecretBearerToken_1234567890"
        val seenReportHeaders = ArrayList<String?>()
        val server = startTlsServer("SAN=ip:127.0.0.1,dns:localhost", token) { method, path, headers, _ ->
            when {
                method == "GET" && path == "/v1/status" ->
                    200 to """{"name":"WindowsDesktop","store":"health.rl","observations":42}"""
                method == "POST" && path == "/v1/record" -> {
                    seenReportHeaders.add(headers["x-klarbefund-report"])
                    201 to """{"stored":7,"skipped":[],"hubReady":6}"""
                }
                method == "POST" && path == "/v1/wearables" ->
                    201 to """{"stored":16,"skipped":[]}"""
                else -> 404 to """{"error":"not found"}"""
            }
        }

        // A Mac certificate made on another network: its SANs no longer name the address we reach
        val wrongSanServer = startTlsServer("SAN=ip:192.168.99.99", token) { _, _, _, _ ->
            200 to """{"name":"Other","store":"health.rl","observations":0}"""
        }
        // A receiver certificate past its notAfter date (never rotated)
        val expiredServer = startTlsServer("SAN=ip:127.0.0.1", token, startDate = "-30d") { _, _, _, _ ->
            200 to """{"name":"Expired","store":"health.rl","observations":3}"""
        }

        try {
            val client = PinnedReceiverClient()
            val goodEp = PairingLink.parse(
                "klarbefund://relate?url=${PairingLink.escapeUnreserved("https://127.0.0.1:${server.port}")}" +
                    "&token=$token&fp=${server.fingerprintHex}&name=WinPC&store=health.rl"
            )

            val st = client.fetchStatus(goodEp)
            assertEquals("WindowsDesktop", st.name)
            assertEquals(42, st.observations)
            // The JDK of this test has no ML-KEM; the probe says so and does not disturb the status
            assertEquals(KeyExchange.PHONE_WITHOUT_ML_KEM, st.keyExchange)

            val rec = client.pushRecord(goodEp, "rpt-2026-09-04", """{"resourceType":"Bundle"}""".toByteArray())
            assertEquals(7, rec.stored)
            assertEquals(6, rec.hubReady)
            assertEquals(listOf("rpt-2026-09-04"), seenReportHeaders)

            val wear = client.pushWearables(goodEp, """{"resourceType":"Bundle"}""".toByteArray())
            assertEquals(16, wear.stored)

            // Wrong leaf fingerprint MUST fail TLS handshake
            val flippedFp = (if (server.fingerprintHex[0] == '0') 'f' else '0') + server.fingerprintHex.substring(1)
            try {
                client.fetchStatus(goodEp.copy(fingerprint = flippedFp))
                fail("Expected pinned TLS handshake failure on mismatched fingerprint")
            } catch (_: SSLException) {
                // Expected
            }

            // The pin is the identity: a SAN that omits the host still connects when the pin matches
            val sanMismatchEp = goodEp.copy(
                url = "https://127.0.0.1:${wrongSanServer.port}",
                fingerprint = wrongSanServer.fingerprintHex,
            )
            assertEquals("Other", client.fetchStatus(sanMismatchEp).name)

            // ...and so does an expired certificate
            val expiredEp = goodEp.copy(
                url = "https://127.0.0.1:${expiredServer.port}",
                fingerprint = expiredServer.fingerprintHex,
            )
            assertEquals("Expired", client.fetchStatus(expiredEp).name)

            // Neither helps without the pin: a SAN-mismatched certificate pinned to another key fails
            try {
                client.fetchStatus(sanMismatchEp.copy(fingerprint = server.fingerprintHex))
                fail("Expected pinned TLS handshake failure on a certificate that is not the pinned one")
            } catch (_: SSLException) {
                // Expected
            }

            // Wrong bearer token cleanly parses ReceiverClientException(401)
            try {
                client.fetchStatus(goodEp.copy(token = "WrongBearerToken_0987654321"))
                fail("Expected 401 ReceiverClientException")
            } catch (ex: ReceiverClientException) {
                assertEquals(401, ex.statusCode)
                assertTrue(ex.message!!.contains("scan the QR code"))
            }
        } finally {
            server.closeServer()
            wrongSanServer.closeServer()
            expiredServer.closeServer()
        }
    }
}
