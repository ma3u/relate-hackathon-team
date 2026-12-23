package red.mabu.klarbefund.sync

import java.net.Inet4Address
import java.net.Inet6Address
import java.net.InetAddress
import java.net.URI
import java.util.Locale

class PairingLinkException(message: String, cause: Throwable? = null) :
    IllegalArgumentException(message, cause)

data class PairingEndpoint(
    val url: String,
    val token: String,
    val fingerprint: String,
    val name: String,
    val store: String,
    /**
     * This receiver takes sealed requests (`seal=1` in the code, or it has done so before): then the
     * token is never sent, and a receiver that cannot answer sealed gets nothing ([SealedExchange]).
     */
    val sealed: Boolean = false,
) {
    val host: String
        get() = URI(url).host.orEmpty().trim('[', ']')

    val normalizedUrl: String
        get() = url.trimEnd('/')

    fun shortFingerprint(): String =
        if (fingerprint.length >= 16) {
            "${fingerprint.substring(0, 8)}:${fingerprint.substring(fingerprint.length - 8)}"
        } else {
            fingerprint
        }

    fun toPairingUri(): String = PairingLink.format(this)
}

/**
 * Parses and validates `klarbefund://relate?url=...&token=...&fp=...&name=...&store=...&seal=1` URIs.
 * Enforces strict transport invariants: `https` only, RFC 1918 private / loopback / link-local /
 * `.local` host only (no public IPs, no CGNAT `100.64.0.0/10`, no userinfo), 64-hex SHA-256
 * leaf fingerprint pin, and a strong bearer token free of control characters.
 */
object PairingLink {
    private val HEX_64 = Regex("^[0-9a-fA-F]{64}$")
    private val IPV4_PATTERN = Regex("^(\\d{1,3})\\.(\\d{1,3})\\.(\\d{1,3})\\.(\\d{1,3})$")
    private val IPV6_SYNTAX = Regex("^[0-9a-fA-F:.%]+$")
    private val LOCAL_HOST_PATTERN =
        Regex("^[a-zA-Z0-9]([a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?(\\.[a-zA-Z0-9]([a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?)*\\.local\\.?$")

    fun parse(rawLink: String): PairingEndpoint {
        val trimmed = rawLink.trim()
        if (trimmed.isEmpty()) {
            throw PairingLinkException("Paste or scan a klarbefund://relate link.")
        }

        val uri = try {
            URI(trimmed)
        } catch (ex: Exception) {
            throw PairingLinkException("Invalid pairing URI format.", ex)
        }

        if (!"klarbefund".equals(uri.scheme, ignoreCase = true) ||
            !"relate".equals(uri.host, ignoreCase = true)
        ) {
            throw PairingLinkException("Expected a klarbefund://relate pairing link.")
        }

        val query = parseRawQuery(uri.rawQuery.orEmpty())
        val rawUrl = query["url"]?.trim()
            ?: throw PairingLinkException("Pairing link is missing 'url'.")
        val token = query["token"]?.trim()
            ?: throw PairingLinkException("Pairing link is missing 'token'.")
        val fpRaw = query["fp"]?.trim()
            ?: throw PairingLinkException("Pairing link is missing 'fp' certificate fingerprint.")

        val targetUri = try {
            URI(rawUrl)
        } catch (ex: Exception) {
            throw PairingLinkException("Pairing target URL is malformed.", ex)
        }

        if (!"https".equals(targetUri.scheme, ignoreCase = true)) {
            throw PairingLinkException("Pairing URL must use https://.")
        }
        if (!targetUri.rawUserInfo.isNullOrEmpty()) {
            throw PairingLinkException("Pairing URL must not embed credentials.")
        }

        val host = targetUri.host
            ?: throw PairingLinkException("Pairing URL is missing host.")
        if (!isAllowedLocalOrPrivateHost(host)) {
            throw PairingLinkException("Only private Wi-Fi, loopback, or .local receivers are allowed (got '$host').")
        }

        val port = targetUri.port
        if (port != -1 && port !in 1..65535) {
            throw PairingLinkException("Invalid pairing port: $port")
        }

        if (!HEX_64.matches(fpRaw)) {
            throw PairingLinkException("Fingerprint 'fp' must be a 64-character SHA-256 hex digest.")
        }
        val fp = fpRaw.lowercase(Locale.ROOT)

        if (token.length < 22 || token.length > 512 || token.any { it.isWhitespace() || it.code < 0x20 || it.code == 0x7f }) {
            throw PairingLinkException("Bearer token must be 22..512 printable non-whitespace characters.")
        }

        val cleanBasePath = targetUri.rawPath.orEmpty().trimEnd('/')
        if (cleanBasePath.isNotEmpty()) {
            throw PairingLinkException("Pairing URL must point to receiver root, not path '$cleanBasePath'.")
        }

        val defaultHost = host.trim('[', ']')
        val name = query["name"]?.trim()?.takeIf { it.isNotEmpty() } ?: defaultHost
        val store = query["store"]?.trim()?.takeIf { it.isNotEmpty() } ?: "health.rl"

        val canonicalPort = if (targetUri.port > 0) ":${targetUri.port}" else ""
        val canonicalHost = if (defaultHost.contains(':')) "[$defaultHost]" else defaultHost
        val canonicalUrl = "https://$canonicalHost$canonicalPort"

        return PairingEndpoint(
            url = canonicalUrl,
            token = token,
            fingerprint = fp,
            name = name,
            store = store,
            sealed = !query["seal"].isNullOrBlank(),
        )
    }

    fun isAllowedLocalOrPrivateHost(rawHost: String): Boolean {
        val candidate = rawHost.trim().trim('[', ']').substringBefore('%')
        if (candidate.isEmpty()) return false
        if ("localhost".equals(candidate, ignoreCase = true)) return true
        if (LOCAL_HOST_PATTERN.matches(candidate)) return true

        val ipv4Match = IPV4_PATTERN.matchEntire(candidate)
        if (ipv4Match != null) {
            val octets = ipv4Match.groupValues.drop(1).map { it.toIntOrNull() ?: return false }
            if (octets.any { it !in 0..255 }) return false
            return isPrivateIpv4(octets[0], octets[1])
        }

        if (candidate.contains(':') && IPV6_SYNTAX.matches(candidate)) {
            return runCatching {
                val addr = InetAddress.getByName(candidate)
                when (addr) {
                    is Inet4Address -> {
                        val b = addr.address
                        isPrivateIpv4(b[0].toInt() and 0xFF, b[1].toInt() and 0xFF)
                    }
                    is Inet6Address -> {
                        if (addr.isLoopbackAddress) return@runCatching true
                        val b = addr.address
                        val b0 = b[0].toInt() and 0xFF
                        val b1 = b[1].toInt() and 0xFF
                        // fc00::/7 unique-local or fe80::/10 link-local
                        (b0 and 0xFE) == 0xFC || (b0 == 0xFE && (b1 and 0xC0) == 0x80)
                    }
                    else -> false
                }
            }.getOrDefault(false)
        }

        return false
    }

    private fun isPrivateIpv4(b0: Int, b1: Int): Boolean =
        b0 == 10 ||
            b0 == 127 ||
            (b0 == 172 && b1 in 16..31) ||
            (b0 == 192 && b1 == 168) ||
            (b0 == 169 && b1 == 254)

    fun format(endpoint: PairingEndpoint): String =
        "klarbefund://relate?" +
            "url=${escapeUnreserved(endpoint.normalizedUrl)}" +
            "&token=${escapeUnreserved(endpoint.token)}" +
            "&fp=${endpoint.fingerprint}" +
            "&name=${escapeUnreserved(endpoint.name)}" +
            "&store=${escapeUnreserved(endpoint.store)}" +
            if (endpoint.sealed) "&seal=1" else ""

    fun escapeUnreserved(value: String): String {
        val bytes = value.toByteArray(Charsets.UTF_8)
        val sb = StringBuilder(bytes.size)
        for (raw in bytes) {
            val b = raw.toInt() and 0xFF
            val safe = (b in 'A'.code..'Z'.code) ||
                (b in 'a'.code..'z'.code) ||
                (b in '0'.code..'9'.code) ||
                b == '-'.code || b == '.'.code || b == '_'.code || b == '~'.code
            if (safe) {
                sb.append(b.toChar())
            } else {
                sb.append(String.format(Locale.ROOT, "%%%02X", b))
            }
        }
        return sb.toString()
    }

    private fun parseRawQuery(rawQuery: String): Map<String, String> {
        if (rawQuery.isEmpty()) return emptyMap()
        val out = LinkedHashMap<String, String>()
        for (pair in rawQuery.split('&')) {
            if (pair.isEmpty()) continue
            val idx = pair.indexOf('=')
            val rawKey = if (idx >= 0) pair.substring(0, idx) else pair
            val rawVal = if (idx >= 0) pair.substring(idx + 1) else ""
            out[percentDecode(rawKey)] = percentDecode(rawVal)
        }
        return out
    }

    private fun percentDecode(input: String): String {
        if (!input.contains('%')) return input
        val out = java.io.ByteArrayOutputStream(input.length)
        var i = 0
        while (i < input.length) {
            val ch = input[i]
            if (ch == '%') {
                if (i + 2 >= input.length) {
                    throw PairingLinkException("Invalid percent-encoding in pairing link.")
                }
                val hi = Character.digit(input[i + 1], 16)
                val lo = Character.digit(input[i + 2], 16)
                if (hi < 0 || lo < 0) {
                    throw PairingLinkException("Invalid hex escape in pairing link.")
                }
                out.write((hi shl 4) or lo)
                i += 3
            } else {
                val bytes = ch.toString().toByteArray(Charsets.UTF_8)
                out.write(bytes, 0, bytes.size)
                i++
            }
        }
        return String(out.toByteArray(), Charsets.UTF_8)
    }
}
