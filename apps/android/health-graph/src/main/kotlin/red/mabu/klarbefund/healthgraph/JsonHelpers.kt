package red.mabu.klarbefund.healthgraph

import org.json.JSONArray
import org.json.JSONObject
import org.json.JSONTokener
import java.math.BigDecimal
import java.math.BigInteger
import java.util.Locale

class HealthGraphException(message: String, cause: Throwable? = null) : RuntimeException(message, cause)

object JsonHelpers {
    fun parseObject(utf8: ByteArray): MutableMap<String, Any?> =
        parseObject(utf8.toString(Charsets.UTF_8))

    fun parseObject(json: String): MutableMap<String, Any?> {
        val parsed = try {
            JSONTokener(json).nextValue()
        } catch (ex: Exception) {
            throw HealthGraphException("invalid JSON: ${ex.message}", ex)
        }
        val obj = parsed as? JSONObject ?: throw HealthGraphException("not a JSON object")
        return toKotlinMap(obj)
    }

    fun toKotlinMap(obj: JSONObject): MutableMap<String, Any?> {
        val out = LinkedHashMap<String, Any?>()
        val keys = obj.keys()
        while (keys.hasNext()) {
            val k = keys.next()
            out[k] = toKotlinValue(obj.get(k))
        }
        return out
    }

    fun toKotlinList(arr: JSONArray): MutableList<Any?> {
        val out = ArrayList<Any?>(arr.length())
        for (i in 0 until arr.length()) {
            out.add(toKotlinValue(arr.get(i)))
        }
        return out
    }

    fun toKotlinValue(raw: Any?): Any? {
        if (raw == null || raw === JSONObject.NULL) return null
        return when (raw) {
            is JSONObject -> toKotlinMap(raw)
            is JSONArray -> toKotlinList(raw)
            is Boolean -> raw
            is String -> raw
            is Byte -> raw.toLong()
            is Short -> raw.toLong()
            is Int -> raw.toLong()
            is Long -> raw
            is BigInteger -> raw.toLong()
            is Float -> raw.toDouble()
            is Double -> raw
            is BigDecimal -> raw.toDouble()
            is Map<*, *> -> {
                val out = LinkedHashMap<String, Any?>()
                for ((k, v) in raw) {
                    if (k is String) out[k] = toKotlinValue(v)
                }
                out
            }
            is List<*> -> raw.mapTo(ArrayList(raw.size)) { toKotlinValue(it) }
            else -> raw
        }
    }

    fun tryGetNumber(value: Any?): Double? = when (value) {
        is Number -> value.toDouble()
        else -> null
    }

    fun normalizeValue(value: Any?): Any? = toKotlinValue(value)

    /**
     * Byte-for-byte equivalent of Python's `json.dumps(value, sort_keys=True)`
     * so deterministic fallback report IDs match Python, Swift, and C#.
     */
    fun pythonDumps(value: Any?): String {
        val sb = StringBuilder()
        appendPythonJson(sb, value)
        return sb.toString()
    }

    private fun appendPythonJson(sb: StringBuilder, value: Any?) {
        if (value == null || value === JSONObject.NULL) {
            sb.append("null")
            return
        }
        when (value) {
            is Boolean -> sb.append(if (value) "true" else "false")
            is Byte, is Short, is Int, is Long, is BigInteger -> sb.append(value.toString())
            is Float -> appendPythonFloat(sb, value.toDouble())
            is Double -> appendPythonFloat(sb, value)
            is BigDecimal -> appendPythonFloat(sb, value.toDouble())
            is String -> appendPythonString(sb, value)
            is Map<*, *> -> {
                sb.append('{')
                val sorted = value.entries
                    .mapNotNull { (k, v) -> if (k is String) k to v else null }
                    .sortedBy { it.first }
                sorted.forEachIndexed { idx, (k, v) ->
                    if (idx > 0) sb.append(", ")
                    appendPythonString(sb, k)
                    sb.append(": ")
                    appendPythonJson(sb, v)
                }
                sb.append('}')
            }
            is Iterable<*> -> {
                sb.append('[')
                var first = true
                for (item in value) {
                    if (!first) sb.append(", ")
                    first = false
                    appendPythonJson(sb, item)
                }
                sb.append(']')
            }
            is Array<*> -> {
                sb.append('[')
                value.forEachIndexed { idx, item ->
                    if (idx > 0) sb.append(", ")
                    appendPythonJson(sb, item)
                }
                sb.append(']')
            }
            else -> sb.append("null")
        }
    }

    private fun appendPythonFloat(sb: StringBuilder, d: Double) {
        val text = d.toString().replace('E', 'e')
        if (!text.contains('.') && !text.contains('e') && d.isFinite()) {
            sb.append(text).append(".0")
        } else {
            sb.append(text)
        }
    }

    private fun appendPythonString(sb: StringBuilder, s: String) {
        sb.append('"')
        for (ch in s) {
            when (ch) {
                '"' -> sb.append("\\\"")
                '\\' -> sb.append("\\\\")
                '\n' -> sb.append("\\n")
                '\r' -> sb.append("\\r")
                '\t' -> sb.append("\\t")
                '\b' -> sb.append("\\b")
                '\u000c' -> sb.append("\\f")
                in '\u0020'..'\u007e' -> sb.append(ch)
                else -> sb.append(String.format(Locale.ROOT, "\\u%04x", ch.code))
            }
        }
        sb.append('"')
    }

    fun toPlainString(value: Any?): String {
        if (value == null || value === JSONObject.NULL) return ""
        return when (value) {
            is Boolean -> if (value) "true" else "false"
            is String -> value
            is Byte, is Short, is Int, is Long, is BigInteger -> value.toString()
            is Float -> formatDoublePlain(value.toDouble())
            is Double -> formatDoublePlain(value)
            is BigDecimal -> formatDoublePlain(value.toDouble())
            is Iterable<*> -> "[" + value.joinToString(", ") { toPlainString(it) } + "]"
            else -> value.toString()
        }
    }

    private fun formatDoublePlain(d: Double): String {
        if (!d.isFinite()) return d.toString()
        if (d % 1.0 == 0.0 && d >= -9e14 && d <= 9e14) {
            return d.toLong().toString()
        }
        return d.toString()
    }

    fun toJsonString(map: Map<String, Any?>): String = toJsonObject(map).toString()

    fun toJsonObject(map: Map<*, *>): JSONObject {
        val obj = JSONObject()
        for ((k, v) in map) {
            if (k is String && v != null) {
                obj.put(k, wrapJsonValue(v))
            }
        }
        return obj
    }

    private fun wrapJsonValue(v: Any?): Any = when (v) {
        null -> JSONObject.NULL
        is JSONObject, is JSONArray, is Boolean, is Number, is String -> v
        is Map<*, *> -> toJsonObject(v)
        is Iterable<*> -> JSONArray().apply {
            for (item in v) {
                put(wrapJsonValue(item))
            }
        }
        is Array<*> -> JSONArray().apply {
            for (item in v) {
                put(wrapJsonValue(item))
            }
        }
        else -> v.toString()
    }
}

@Suppress("UNCHECKED_CAST")
fun Map<String, Any?>.getObject(key: String): MutableMap<String, Any?>? {
    val v = this[key] ?: return null
    return v as? MutableMap<String, Any?> ?: (v as? Map<String, Any?>)?.toMutableMap()
}

@Suppress("UNCHECKED_CAST")
fun Map<String, Any?>.getObjects(key: String): List<MutableMap<String, Any?>> {
    val v = this[key] as? Iterable<*> ?: return emptyList()
    val out = ArrayList<MutableMap<String, Any?>>()
    for (item in v) {
        when (item) {
            is MutableMap<*, *> -> out.add(item as MutableMap<String, Any?>)
            is Map<*, *> -> out.add((item as Map<String, Any?>).toMutableMap())
        }
    }
    return out
}

fun Map<String, Any?>.getStringValue(key: String): String? =
    this[key] as? String

fun Map<String, Any?>.getNonEmptyText(key: String): String? =
    (this[key] as? String)?.takeIf { it.isNotEmpty() }

fun Map<String, Any?>.getLongValue(key: String): Long? {
    val v = this[key] ?: return null
    return if (v is Number) v.toLong() else null
}
