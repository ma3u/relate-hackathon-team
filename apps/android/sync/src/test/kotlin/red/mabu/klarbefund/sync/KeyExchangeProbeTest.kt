package red.mabu.klarbefund.sync

import org.conscrypt.Conscrypt
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import java.io.IOException
import java.net.InetAddress
import java.net.Socket
import java.security.KeyStore
import java.security.Provider
import java.security.cert.X509Certificate
import java.util.concurrent.CompletableFuture
import java.util.concurrent.TimeUnit
import javax.net.ssl.KeyManagerFactory
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLException
import javax.net.ssl.SSLServerSocket
import javax.net.ssl.SSLSocket
import javax.net.ssl.X509TrustManager

/**
 * Issue #75: the probe against real handshakes. Conscrypt is the TLS library of Android, and it can
 * name the group it negotiated (Android's own copy keeps that to itself), so it checks the probe.
 */
class KeyExchangeProbeTest {
    @get:Rule
    val tempFolder = TemporaryFolder()

    private val conscrypt: Provider = Conscrypt.newProvider()

    private object TrustAll : X509TrustManager {
        override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) = Unit
        override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) = Unit
        override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
    }

    private fun serverContext(): SSLContext {
        val file = File(tempFolder.root, "receiver.p12")
        val process = ProcessBuilder(
            File(System.getProperty("java.home"), "bin/keytool").path,
            "-genkeypair", "-alias", "receiver", "-keyalg", "EC", "-groupname", "secp384r1",
            "-sigalg", "SHA384withECDSA", "-dname", "CN=Relate Health Graph (local)", "-validity", "10",
            "-storetype", "PKCS12", "-keystore", file.path, "-storepass", PASS, "-keypass", PASS,
        ).redirectErrorStream(true).start()
        val out = process.inputStream.bufferedReader().readText()
        check(process.waitFor() == 0) { "keytool failed: $out" }
        val store = KeyStore.getInstance("PKCS12")
        file.inputStream().use { store.load(it, PASS.toCharArray()) }
        val keys = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm())
        keys.init(store, PASS.toCharArray())
        return SSLContext.getInstance("TLS", conscrypt).apply { init(keys.keyManagers, null, null) }
    }

    /** Probes a receiver limited to [serverGroups]; returns the result and the group the server reports. */
    private fun probe(
        clientProvider: Provider?,
        serverGroups: Array<String>,
        serverProtocols: Array<String> = arrayOf("TLSv1.3", "TLSv1.2"),
        trust: X509TrustManager = TrustAll,
    ): Pair<KeyExchange, String?> {
        val loopback = InetAddress.getByName("127.0.0.1")
        val listener = serverContext().serverSocketFactory.createServerSocket(0, 1, loopback) as SSLServerSocket
        listener.use {
            listener.soTimeout = TIMEOUT_MS
            val group = CompletableFuture.supplyAsync {
                (listener.accept() as SSLSocket).use { peer ->
                    peer.soTimeout = TIMEOUT_MS
                    peer.enabledProtocols = serverProtocols
                    Conscrypt.setNamedGroups(peer, serverGroups)
                    peer.startHandshake()
                    Conscrypt.getGroupName(peer).also { peer.inputStream.read() } // until the client is done
                }
            }
            val context = if (clientProvider == null) SSLContext.getInstance("TLS")
            else SSLContext.getInstance("TLS", clientProvider)
            context.init(null, arrayOf(trust), null)
            val result = Socket(loopback, listener.localPort).use { socket ->
                socket.soTimeout = TIMEOUT_MS
                KeyExchangeProbe.negotiate(context.createSSLEngine("127.0.0.1", listener.localPort), socket)
            }
            return result to group.get(TIMEOUT_MS.toLong(), TimeUnit.MILLISECONDS)
        }
    }

    @Test
    fun bothSidesHaveMlKem() {
        val (result, group) = probe(conscrypt, arrayOf("X25519MLKEM768", "X25519"))
        assertEquals("X25519MLKEM768", group)
        assertEquals(KeyExchange.ML_KEM, result)
    }

    @Test
    fun computerWithoutMlKem() {
        val (result, group) = probe(conscrypt, arrayOf("X25519"))
        assertEquals("X25519", group)
        assertEquals(KeyExchange.COMPUTER_WITHOUT_ML_KEM, result)
    }

    /** P-384 is not among the key shares a client sends first, so the server asks again. */
    @Test
    fun computerWithoutMlKemAfterAHelloRetryRequest() {
        val (result, group) = probe(conscrypt, arrayOf("P-384"))
        assertEquals("P-384", group?.replace("secp384r1", "P-384"))
        assertEquals(KeyExchange.COMPUTER_WITHOUT_ML_KEM, result)
    }

    @Test
    fun computerWithTls12Only() {
        val (result, _) = probe(conscrypt, arrayOf("X25519MLKEM768", "X25519"), arrayOf("TLSv1.2"))
        assertEquals(KeyExchange.COMPUTER_WITHOUT_ML_KEM, result)
    }

    /** The JDK's own TLS has no ML-KEM before JDK 27: it stands in for a phone without it. */
    @Test
    fun phoneWithoutMlKem() {
        val (result, group) = probe(null, arrayOf("X25519MLKEM768", "X25519"))
        assertEquals("X25519", group)
        assertEquals(KeyExchange.PHONE_WITHOUT_ML_KEM, result)
    }

    /** A receiver whose certificate the phone rejects gives no answer, not a wrong one. */
    @Test
    fun rejectedCertificateGivesNoAnswer() {
        val rejectAll = object : X509TrustManager by TrustAll {
            override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) =
                throw java.security.cert.CertificateException("not the pinned one")
        }
        assertThrows(SSLException::class.java) {
            probe(conscrypt, arrayOf("X25519MLKEM768"), trust = rejectAll)
        }
    }

    @Test
    fun aReceiverThatHangsUpGivesNoAnswer() {
        java.net.ServerSocket(0, 1, InetAddress.getByName("127.0.0.1")).use { listener ->
            CompletableFuture.runAsync { listener.accept().close() }
            Socket("127.0.0.1", listener.localPort).use { socket ->
                socket.soTimeout = TIMEOUT_MS
                assertThrows(IOException::class.java) {
                    KeyExchangeProbe.negotiate(SSLContext.getDefault().createSSLEngine(), socket)
                }
            }
        }
    }

    @Test
    fun truncatedOrForeignBytesAreNotAHello() {
        assertNull(TlsHello.serverHello(ByteArray(0)))
        assertNull(TlsHello.serverHello("HTTP/1.1 400 Bad Request\r\n\r\n".toByteArray()))
        assertNull(TlsHello.serverHello(byteArrayOf(22, 3, 3, 0, 4, 2, 0, 0, 90)))
        assertNull(TlsHello.offeredGroups(byteArrayOf(22, 3, 1, 0, 90, 1)))
    }

    private companion object {
        const val PASS = "testpass123"
        const val TIMEOUT_MS = 10_000
    }
}
