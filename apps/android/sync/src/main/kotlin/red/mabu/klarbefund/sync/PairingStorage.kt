package red.mabu.klarbefund.sync

import org.json.JSONObject
import red.mabu.klarbefund.healthgraph.JsonHelpers
import red.mabu.klarbefund.healthgraph.KeyProtector
import red.mabu.klarbefund.healthgraph.getNonEmptyText
import red.mabu.klarbefund.healthgraph.getObject
import java.io.File
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.util.UUID

data class PairedReceiverRecord(
    val endpoint: PairingEndpoint,
    val pairedAtIso: String,
    // Off until the person turns them on for this receiver (a new endpoint starts off again).
    val autoSendReports: Boolean = false,
    val autoSendWearables: Boolean = false,
    val sentReportHashes: Map<String, String> = emptyMap(),
    val lastWearablesHash: String? = null,
    val lastSyncedAtIso: String? = null,
    val lastSyncSummary: String? = null,
)

/**
 * Persists the paired receiver endpoint, bearer token, certificate pin, and sync state
 * encrypted via `KeyProtector` (`AndroidKeystoreProtector` `"KBA2"` on Android devices; older
 * `"KBA1"` files are re-protected on load).
 */
class PairingStorage(
    private val pairingDir: File,
    private val keyProtector: KeyProtector,
) {
    private val file: File = File(pairingDir, "pairing.enc")

    @Synchronized
    fun load(): PairedReceiverRecord? {
        if (!file.exists()) return null
        val blob = file.readBytes()
        val plain = keyProtector.unprotect(blob)
        if (keyProtector.needsRewrap(blob)) {
            // Made with the older wrapping key: protect it again with the current one. If that
            // fails, the old file stays and still loads.
            runCatching { writeAtomic(file, keyProtector.protect(plain)) }
        }
        val map = JsonHelpers.parseObject(plain)
        val epMap = map.getObject("endpoint") ?: return null
        val url = epMap.getNonEmptyText("url") ?: return null
        val token = epMap.getNonEmptyText("token") ?: return null
        val fp = epMap.getNonEmptyText("fingerprint") ?: return null
        val endpoint = PairingLink.parse(
            PairingLink.format(
                PairingEndpoint(
                    url = url,
                    token = token,
                    fingerprint = fp,
                    name = epMap.getNonEmptyText("name") ?: url,
                    store = epMap.getNonEmptyText("store") ?: "health.rl",
                    sealed = (epMap["sealed"] as? Boolean) ?: false,
                )
            )
        )
        val hashesMap = LinkedHashMap<String, String>()
        map.getObject("sentReportHashes")?.forEach { (k, v) ->
            if (v is String && v.isNotEmpty()) hashesMap[k] = v
        }
        return PairedReceiverRecord(
            endpoint = endpoint,
            pairedAtIso = map.getNonEmptyText("pairedAtIso") ?: "",
            autoSendReports = (map["autoSendReports"] as? Boolean) ?: false,
            autoSendWearables = (map["autoSendWearables"] as? Boolean) ?: false,
            sentReportHashes = hashesMap,
            lastWearablesHash = map.getNonEmptyText("lastWearablesHash"),
            lastSyncedAtIso = map.getNonEmptyText("lastSyncedAtIso"),
            lastSyncSummary = map.getNonEmptyText("lastSyncSummary"),
        )
    }

    @Synchronized
    fun save(record: PairedReceiverRecord) {
        pairingDir.mkdirs()
        val payload = linkedMapOf<String, Any?>(
            "endpoint" to mapOf(
                "url" to record.endpoint.normalizedUrl,
                "token" to record.endpoint.token,
                "fingerprint" to record.endpoint.fingerprint,
                "name" to record.endpoint.name,
                "store" to record.endpoint.store,
                "sealed" to record.endpoint.sealed,
            ),
            "pairedAtIso" to record.pairedAtIso,
            "autoSendReports" to record.autoSendReports,
            "autoSendWearables" to record.autoSendWearables,
            "sentReportHashes" to record.sentReportHashes,
            "lastWearablesHash" to record.lastWearablesHash,
            "lastSyncedAtIso" to record.lastSyncedAtIso,
            "lastSyncSummary" to record.lastSyncSummary,
        )
        val plain = JsonHelpers.toJsonString(payload).toByteArray(Charsets.UTF_8)
        val protectedBlob = keyProtector.protect(plain)
        writeAtomic(file, protectedBlob)
    }

    @Synchronized
    fun forget() {
        if (file.exists()) {
            file.delete()
        }
    }

    private fun writeAtomic(target: File, bytes: ByteArray) {
        val abs = target.absoluteFile
        abs.parentFile?.mkdirs()
        val tmp = File(abs.parentFile, "${abs.name}.tmp-${UUID.randomUUID()}")
        try {
            tmp.writeBytes(bytes)
            runCatching {
                Files.move(
                    tmp.toPath(),
                    abs.toPath(),
                    StandardCopyOption.REPLACE_EXISTING,
                    StandardCopyOption.ATOMIC_MOVE,
                )
            }.getOrElse {
                Files.move(tmp.toPath(), abs.toPath(), StandardCopyOption.REPLACE_EXISTING)
            }
        } finally {
            if (tmp.exists()) tmp.delete()
        }
    }
}
