package red.mabu.klarbefund.sync

import java.io.ByteArrayOutputStream
import java.io.EOFException
import java.io.IOException
import java.net.Socket
import java.nio.ByteBuffer
import javax.net.ssl.SSLEngine
import javax.net.ssl.SSLEngineResult.HandshakeStatus
import javax.net.ssl.SSLEngineResult.Status
import javax.net.ssl.SSLException

/**
 * Whether this phone and the paired computer agree their key with ML-KEM, the new NIST standard
 * (issue #75, after the NSA/CISA warning of 2 December 2026). Without it the transfer still works,
 * and the app says so: warn, do not refuse.
 */
enum class KeyExchange {
    /** The key comes from ML-KEM together with the classical method (X25519MLKEM768). */
    ML_KEM,

    /** Classical only: this phone's Android does not offer ML-KEM. */
    PHONE_WITHOUT_ML_KEM,

    /** Classical only: the phone offered ML-KEM and the computer did not take it. */
    COMPUTER_WITHOUT_ML_KEM,
}

/**
 * Finds out which key exchange the phone and the receiver negotiate.
 *
 * Android has no public API that names the negotiated group, and its version does not settle it
 * (Conscrypt is updated through Google Play). So this does one complete handshake through an
 * [SSLEngine], which hands over the raw bytes, and reads the group from the two hello messages:
 * they are not encrypted. The engine must come from the same [javax.net.ssl.SSLContext] settings as
 * the transfer. The handshake runs to its end because only then are the hello messages (and the
 * pinned certificate) known to be genuine. No request and no token is sent.
 */
internal object KeyExchangeProbe {
    fun negotiate(engine: SSLEngine, socket: Socket): KeyExchange {
        val (sent, received) = handshake(engine, socket)
        val offered = TlsHello.offeredGroups(sent)
            ?: throw SSLException("No ClientHello in the handshake")
        val hello = TlsHello.serverHello(received)
            ?: throw SSLException("No ServerHello in the handshake")
        return when {
            hello.group in TlsHello.ML_KEM_GROUPS -> KeyExchange.ML_KEM
            offered.any { it in TlsHello.ML_KEM_GROUPS } -> KeyExchange.COMPUTER_WITHOUT_ML_KEM
            else -> KeyExchange.PHONE_WITHOUT_ML_KEM
        }
    }

    /** Runs the client handshake to its end; returns the bytes sent and received. */
    private fun handshake(engine: SSLEngine, socket: Socket): Pair<ByteArray, ByteArray> {
        val input = socket.getInputStream()
        val output = socket.getOutputStream()
        val sent = ByteArrayOutputStream()
        val received = ByteArrayOutputStream()
        val nothing = ByteBuffer.allocate(0)
        val netOut = ByteBuffer.allocate(engine.session.packetBufferSize)
        val app = ByteBuffer.allocate(engine.session.applicationBufferSize)
        val chunk = ByteArray(8192)
        // Always ready to be read from; refilled only when the engine asks for more.
        var netIn = ByteBuffer.allocate(0)

        fun flush() {
            netOut.flip()
            output.write(netOut.array(), 0, netOut.limit())
            output.flush()
            sent.write(netOut.array(), 0, netOut.limit())
            netOut.clear()
        }

        engine.useClientMode = true
        engine.beginHandshake()
        var status = engine.handshakeStatus
        while (status != HandshakeStatus.FINISHED && status != HandshakeStatus.NOT_HANDSHAKING) {
            when (status) {
                HandshakeStatus.NEED_WRAP -> {
                    val result = engine.wrap(nothing, netOut)
                    if (result.status != Status.OK) throw SSLException("Handshake stopped: ${result.status}")
                    flush()
                    status = result.handshakeStatus
                }
                HandshakeStatus.NEED_UNWRAP -> {
                    val result = engine.unwrap(netIn, app)
                    app.clear()
                    when (result.status) {
                        Status.OK -> Unit
                        Status.BUFFER_UNDERFLOW -> {
                            val n = input.read(chunk)
                            if (n < 0) throw EOFException("The receiver closed the connection during the handshake")
                            received.write(chunk, 0, n)
                            if (received.size() > MAX_HANDSHAKE_BYTES) throw IOException("Handshake too long")
                            netIn = ByteBuffer.allocate(netIn.remaining() + n).put(netIn).put(chunk, 0, n)
                                .apply { flip() }
                        }
                        else -> throw SSLException("Handshake stopped: ${result.status}")
                    }
                    status = result.handshakeStatus
                }
                HandshakeStatus.NEED_TASK -> {
                    generateSequence { engine.delegatedTask }.forEach { it.run() }
                    status = engine.handshakeStatus
                }
                else -> throw SSLException("Unexpected handshake state $status")
            }
        }

        // Say goodbye; the result stands even if the receiver has already hung up.
        runCatching {
            engine.closeOutbound()
            engine.wrap(nothing, netOut)
            flush()
        }
        return sent.toByteArray() to received.toByteArray()
    }

    private const val MAX_HANDSHAKE_BYTES = 256 * 1024
}

/** Reads the named groups from the unencrypted hello messages of a TLS handshake (RFC 8446). */
internal object TlsHello {
    /**
     * SecP256r1MLKEM768, X25519MLKEM768, SecP384r1MLKEM1024 (RFC 10024) and ML-KEM-512/768/1024 alone.
     */
    val ML_KEM_GROUPS = setOf(0x11EB, 0x11EC, 0x11ED, 0x0200, 0x0201, 0x0202)

    /** [group] is null when the server chose TLS 1.2, which has no ML-KEM. */
    data class ServerHello(val group: Int?)

    fun offeredGroups(clientBytes: ByteArray): List<Int>? = parse(clientBytes, CLIENT_HELLO) { body ->
        body.skip(2 + 32) // version, random
        body.skip(body.u8()) // session id
        body.skip(body.u16()) // cipher suites
        body.skip(body.u8()) // compression methods
        val groups = body.extension(SUPPORTED_GROUPS)
        if (groups == null) emptyList() else List(groups.u16() / 2) { groups.u16() }
    }

    /**
     * The first ServerHello is enough: if it is a HelloRetryRequest, it names the group that the
     * final one must use too, and its key_share starts with the group in both forms.
     */
    fun serverHello(serverBytes: ByteArray): ServerHello? = parse(serverBytes, SERVER_HELLO) { body ->
        body.skip(2 + 32) // version, random
        body.skip(body.u8()) // session id
        body.skip(2 + 1) // cipher suite, compression method
        ServerHello(body.extension(KEY_SHARE)?.u16())
    }

    /** The first handshake message, which may be spread over several records; null if it is not [type]. */
    private fun <T> parse(bytes: ByteArray, type: Int, read: (Reader) -> T): T? = try {
        val message = ByteArrayOutputStream()
        val records = Reader(bytes)
        while (records.hasMore() && records.u8() == HANDSHAKE_RECORD) {
            records.skip(2) // legacy version
            message.write(records.take(records.u16()))
        }
        val handshake = Reader(message.toByteArray())
        if (handshake.u8() != type) null
        else read(Reader(handshake.take((handshake.u8() shl 16) or handshake.u16())))
    } catch (_: IndexOutOfBoundsException) {
        null
    }

    private class Reader(private val bytes: ByteArray) {
        private var pos = 0

        fun hasMore() = pos < bytes.size
        fun u8(): Int = bytes[pos++].toInt() and 0xFF
        fun u16(): Int = (u8() shl 8) or u8()
        fun skip(n: Int) {
            take(n)
        }
        fun take(n: Int): ByteArray {
            if (n > bytes.size - pos) throw IndexOutOfBoundsException()
            return bytes.copyOfRange(pos, pos + n).also { pos += n }
        }

        /** Reads the extension block that ends a hello message; an old TLS 1.2 hello may have none. */
        fun extension(type: Int): Reader? {
            if (!hasMore()) return null
            val block = Reader(take(u16()))
            while (block.hasMore()) {
                val found = block.u16()
                val data = block.take(block.u16())
                if (found == type) return Reader(data)
            }
            return null
        }
    }

    private const val HANDSHAKE_RECORD = 22
    private const val CLIENT_HELLO = 1
    private const val SERVER_HELLO = 2
    private const val SUPPORTED_GROUPS = 10
    private const val KEY_SHARE = 51
}
