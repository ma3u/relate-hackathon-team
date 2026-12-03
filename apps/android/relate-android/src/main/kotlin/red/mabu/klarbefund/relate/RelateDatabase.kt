package red.mabu.klarbefund.relate

import org.json.JSONObject
import java.io.Closeable

class RelateNativeBridgeException(message: String) : RuntimeException(message)

class RelateException(
    message: String,
    val code: String? = null,
    val gqlStatus: String? = null,
    val stage: String? = null,
    val retryable: Boolean = false,
) : RuntimeException(message) {
    companion object {
        fun fromNativeMessage(raw: String?): RelateException {
            val trimmed = raw?.trim().orEmpty()
            if (trimmed.startsWith("{")) {
                try {
                    val obj = JSONObject(trimmed)
                    val code = obj.optString("code").takeIf { it.isNotEmpty() }
                    val gql = obj.optString("gql_status").takeIf { it.isNotEmpty() }
                    val stage = obj.optString("stage").takeIf { it.isNotEmpty() }
                    val retryable = obj.optBoolean("retryable", false)
                    val msg = obj.optString("message").takeIf { it.isNotEmpty() } ?: trimmed
                    return RelateException(msg, code, gql, stage, retryable)
                } catch (_: Exception) {
                    // Fall back to raw message if not ADR-0502 JSON
                }
            }
            return RelateException(trimmed.ifEmpty { "Relate native error" })
        }
    }
}

internal object NativeRelate {
    private const val EXPECTED_ABI_VERSION = 2

    init {
        System.loadLibrary("klarbefund_jni")
        val actual = abiVersion()
        if (actual != EXPECTED_ABI_VERSION) {
            throw RelateException("Incompatible librelate_ffi ABI version $actual (expected $EXPECTED_ABI_VERSION)")
        }
    }

    @JvmStatic
    external fun abiVersion(): Int

    @JvmStatic
    external fun openDatabase(uri: String, readOnly: Boolean): Long

    @JvmStatic
    external fun closeDatabase(dbHandle: Long)

    @JvmStatic
    external fun checkpoint(dbHandle: Long)

    @JvmStatic
    external fun connect(dbHandle: Long, namespaceOrNull: String?): Long

    @JvmStatic
    external fun disconnect(connHandle: Long)

    @JvmStatic
    external fun setStatementTimeout(connHandle: Long, timeoutMs: Long)

    @JvmStatic
    external fun begin(connHandle: Long)

    @JvmStatic
    external fun commit(connHandle: Long): String?

    @JvmStatic
    external fun rollback(connHandle: Long)

    @JvmStatic
    external fun paramsNew(): Long

    @JvmStatic
    external fun paramsFree(paramsHandle: Long)

    @JvmStatic
    external fun paramsPutNull(paramsHandle: Long, name: String?)

    @JvmStatic
    external fun paramsPutBool(paramsHandle: Long, name: String?, value: Boolean)

    @JvmStatic
    external fun paramsPutInt(paramsHandle: Long, name: String?, value: Long)

    @JvmStatic
    external fun paramsPutFloat(paramsHandle: Long, name: String?, value: Double)

    @JvmStatic
    external fun paramsPutString(paramsHandle: Long, name: String?, utf8Bytes: ByteArray)

    @JvmStatic
    external fun paramsPutList(paramsHandle: Long, name: String?): Long

    @JvmStatic
    external fun paramsPutMap(paramsHandle: Long, name: String?): Long

    @JvmStatic
    external fun queryParams(connHandle: Long, cypher: String, paramsHandle: Long): List<Map<String, Any?>>

    inline fun <T> guard(block: () -> T): T {
        try {
            return block()
        } catch (ex: RelateNativeBridgeException) {
            throw RelateException.fromNativeMessage(ex.message)
        }
    }

    fun buildParams(params: Map<String, Any?>): Long {
        val root = paramsNew()
        try {
            for ((k, v) in params) {
                putEntry(root, k, v)
            }
            return root
        } catch (t: Throwable) {
            paramsFree(root)
            throw if (t is RelateNativeBridgeException) RelateException.fromNativeMessage(t.message) else t
        }
    }

    private fun putEntry(handle: Long, name: String?, value: Any?) {
        when (value) {
            null -> paramsPutNull(handle, name)
            is Boolean -> paramsPutBool(handle, name, value)
            is Byte -> paramsPutInt(handle, name, value.toLong())
            is Short -> paramsPutInt(handle, name, value.toLong())
            is Int -> paramsPutInt(handle, name, value.toLong())
            is Long -> paramsPutInt(handle, name, value)
            is Float -> paramsPutFloat(handle, name, value.toDouble())
            is Double -> paramsPutFloat(handle, name, value)
            is String -> paramsPutString(handle, name, value.toByteArray(Charsets.UTF_8))
            is List<*> -> {
                val child = paramsPutList(handle, name)
                for (item in value) {
                    putEntry(child, null, item)
                }
            }
            is Array<*> -> {
                val child = paramsPutList(handle, name)
                for (item in value) {
                    putEntry(child, null, item)
                }
            }
            is Map<*, *> -> {
                val child = paramsPutMap(handle, name)
                for ((mk, mv) in value) {
                    val key = mk as? String
                        ?: throw IllegalArgumentException("Cypher map keys must be strings, got ${mk?.javaClass?.name}")
                    putEntry(child, key, mv)
                }
            }
            else -> throw IllegalArgumentException("Unsupported Relate Cypher parameter type: ${value.javaClass.name}")
        }
    }
}

class RelateDatabase private constructor(private var handle: Long) : Closeable {
    companion object {
        fun abiVersion(): Int = NativeRelate.guard { NativeRelate.abiVersion() }

        fun open(pathOrUri: String): RelateDatabase {
            val h = NativeRelate.guard { NativeRelate.openDatabase(pathOrUri, false) }
            return RelateDatabase(h)
        }

        fun openReadOnly(pathOrUri: String): RelateDatabase {
            val h = NativeRelate.guard { NativeRelate.openDatabase(pathOrUri, true) }
            return RelateDatabase(h)
        }
    }

    @Synchronized
    fun connect(namespace: String? = null): RelateConnection {
        val h = ensureOpen()
        val conn = NativeRelate.guard { NativeRelate.connect(h, namespace) }
        return RelateConnection(conn)
    }

    @Synchronized
    fun checkpoint() {
        val h = ensureOpen()
        NativeRelate.guard { NativeRelate.checkpoint(h) }
    }

    @Synchronized
    override fun close() {
        val h = handle
        if (h != 0L) {
            handle = 0L
            NativeRelate.closeDatabase(h)
        }
    }

    private fun ensureOpen(): Long {
        if (handle == 0L) throw RelateException("RelateDatabase is closed")
        return handle
    }
}

class RelateConnection internal constructor(private var handle: Long) : Closeable {
    @Synchronized
    fun query(cypher: String, params: Map<String, Any?>? = null): List<Map<String, Any?>> {
        val h = ensureOpen()
        val paramsPtr = if (params.isNullOrEmpty()) 0L else NativeRelate.buildParams(params)
        return try {
            NativeRelate.guard { NativeRelate.queryParams(h, cypher, paramsPtr) }
        } finally {
            if (paramsPtr != 0L) {
                NativeRelate.paramsFree(paramsPtr)
            }
        }
    }

    @Synchronized
    fun execute(cypher: String, params: Map<String, Any?>? = null) {
        query(cypher, params)
    }

    @Synchronized
    fun setStatementTimeout(timeoutMs: Long) {
        val h = ensureOpen()
        NativeRelate.guard { NativeRelate.setStatementTimeout(h, timeoutMs) }
    }

    @Synchronized
    fun begin() {
        val h = ensureOpen()
        NativeRelate.guard { NativeRelate.begin(h) }
    }

    @Synchronized
    fun commit(): String? {
        val h = ensureOpen()
        return NativeRelate.guard { NativeRelate.commit(h) }
    }

    @Synchronized
    fun rollback() {
        val h = ensureOpen()
        NativeRelate.guard { NativeRelate.rollback(h) }
    }

    @Synchronized
    fun <T> transaction(block: (RelateConnection) -> T): T {
        begin()
        return try {
            val result = block(this)
            commit()
            result
        } catch (t: Throwable) {
            try {
                rollback()
            } catch (_: Throwable) {
                // Keep original exception
            }
            throw t
        }
    }

    @Synchronized
    override fun close() {
        val h = handle
        if (h != 0L) {
            handle = 0L
            NativeRelate.disconnect(h)
        }
    }

    private fun ensureOpen(): Long {
        if (handle == 0L) throw RelateException("RelateConnection is closed")
        return handle
    }
}
