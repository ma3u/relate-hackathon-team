package red.mabu.klarbefund.sync

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.withContext
import red.mabu.klarbefund.healthgraph.FhirBundleExporter
import red.mabu.klarbefund.healthgraph.VaultController
import java.time.Instant

data class SyncState(
    val pairedRecord: PairedReceiverRecord? = null,
    val receiverStatus: ReceiverStatus? = null,
    val isBusy: Boolean = false,
    val lastSyncSummary: String? = null,
    val error: String? = null,
) {
    val isPaired: Boolean
        get() = pairedRecord != null
}

/**
 * What a pairing link would do, shown to the person before anything is stored: the receiver it
 * names and, when one is paired already, the pairing it would replace.
 */
data class PairingPreview(
    val endpoint: PairingEndpoint,
    val current: PairingEndpoint?,
) {
    /** The link names the receiver that is paired now (same url and certificate fingerprint). */
    val sameReceiver: Boolean
        get() = current != null &&
            current.normalizedUrl == endpoint.normalizedUrl &&
            current.fingerprint == endpoint.fingerprint

    /** Confirming would overwrite a pairing with a different receiver. */
    val replacesExisting: Boolean
        get() = current != null && !sameReceiver
}

data class SyncRunResult(
    val reportsSent: Int,
    val reportsSkippedUnchanged: Int,
    val observationsSent: Int,
    val wearableWeeksSent: Int,
    val wearableSkippedUnchanged: Boolean,
    val receiverObservations: Int?,
)

/**
 * Orchestrates QR pairing, encrypted credential persistence (`PairingStorage`), and incremental
 * delta synchronization from Android's sealed/unlocked Relate store to Windows/Mac over pinned TLS.
 */
class SyncManager(
    private val vaultController: VaultController,
    private val storage: PairingStorage,
    private val transport: ReceiverTransport = PinnedReceiverClient(),
) {
    private val _state = MutableStateFlow(loadInitialState())
    val state: StateFlow<SyncState> = _state.asStateFlow()

    private val _pendingLink = MutableStateFlow<String?>(null)

    /**
     * A pairing link (deep link, QR scan or paste) waiting for the person to confirm it. Nothing
     * is paired from it until [confirmPairing]; the UI asks only while the vault is unlocked.
     */
    val pendingLink: StateFlow<String?> = _pendingLink.asStateFlow()

    fun offerPairingLink(rawLink: String) {
        _pendingLink.value = rawLink
    }

    fun dismissPendingLink() {
        _pendingLink.value = null
    }

    /** Parses and validates [rawLink] (see [PairingLink.parse]) without storing or contacting anything. */
    fun previewLink(rawLink: String): PairingPreview =
        PairingPreview(
            endpoint = PairingLink.parse(rawLink),
            current = _state.value.pairedRecord?.endpoint,
        )

    /** Pairs with the receiver the person confirmed in the UI; requires an unlocked vault. */
    suspend fun confirmPairing(preview: PairingPreview): ReceiverStatus {
        if (!vaultController.state.value.isUnlocked) {
            throw IllegalStateException("Unlock the health vault before pairing.")
        }
        return pairWithEndpoint(preview.endpoint)
    }

    private fun loadInitialState(): SyncState {
        val loaded = runCatching { storage.load() }.getOrNull()
        return SyncState(
            pairedRecord = loaded,
            lastSyncSummary = loaded?.lastSyncSummary,
        )
    }

    /**
     * Pairs straight from a link, without asking. The app never calls this for a link it did not
     * show the person first: it goes through [previewLink] and [confirmPairing].
     */
    suspend fun pairWithLink(rawLink: String): ReceiverStatus = pairWithEndpoint(PairingLink.parse(rawLink))

    private suspend fun pairWithEndpoint(endpoint: PairingEndpoint): ReceiverStatus {
        _state.value = _state.value.copy(isBusy = true, error = null)
        return try {
            val status = withContext(Dispatchers.IO) {
                transport.fetchStatus(endpoint)
            }
            val now = Instant.now().toString()
            val existing = storage.load()
            val sameEndpoint = existing?.endpoint?.normalizedUrl == endpoint.normalizedUrl &&
                existing.endpoint.fingerprint == endpoint.fingerprint
            val record = PairedReceiverRecord(
                endpoint = endpoint.copy(name = status.name, store = status.store, sealed = endpoint.sealed || status.sealed),
                pairedAtIso = now,
                // Toggles belong to one receiver: a new url or fingerprint starts with both off.
                autoSendReports = sameEndpoint && existing?.autoSendReports == true,
                autoSendWearables = sameEndpoint && existing?.autoSendWearables == true,
                sentReportHashes = if (sameEndpoint) existing?.sentReportHashes.orEmpty() else emptyMap(),
                lastWearablesHash = if (sameEndpoint) existing?.lastWearablesHash else null,
                lastSyncedAtIso = if (sameEndpoint) existing?.lastSyncedAtIso else null,
                lastSyncSummary = "Paired with ${status.name} (${status.observations} observations on desktop)",
            )
            withContext(Dispatchers.IO) {
                storage.save(record)
            }
            _state.value = SyncState(
                pairedRecord = record,
                receiverStatus = status,
                isBusy = false,
                lastSyncSummary = record.lastSyncSummary,
                error = null,
            )
            if (vaultController.state.value.isUnlocked) {
                vaultController.recordActivity("Paired with ${status.name} (${endpoint.shortFingerprint()})")
            }
            status
        } catch (t: Throwable) {
            if (t is CancellationException) {
                _state.value = _state.value.copy(isBusy = false)
                throw t
            }
            _state.value = _state.value.copy(
                isBusy = false,
                error = t.message ?: t.javaClass.simpleName,
            )
            throw t
        }
    }

    /** Once the receiver has answered sealed, this pairing accepts nothing less. */
    private fun PairedReceiverRecord.withSeal(status: ReceiverStatus?): PairedReceiverRecord =
        if (status?.sealed == true) copy(endpoint = endpoint.copy(sealed = true)) else this

    suspend fun refreshStatus(): ReceiverStatus {
        val current = _state.value.pairedRecord ?: storage.load()
            ?: throw IllegalStateException("Not paired yet.")
        _state.value = _state.value.copy(isBusy = true, error = null)
        return try {
            val status = withContext(Dispatchers.IO) {
                transport.fetchStatus(current.endpoint)
            }
            val updated = current.withSeal(status)
            if (updated != current) withContext(Dispatchers.IO) { storage.save(updated) }
            _state.value = _state.value.copy(
                pairedRecord = updated,
                receiverStatus = status,
                isBusy = false,
                error = null,
            )
            status
        } catch (t: Throwable) {
            if (t is CancellationException) {
                _state.value = _state.value.copy(isBusy = false)
                throw t
            }
            _state.value = _state.value.copy(
                isBusy = false,
                error = t.message ?: t.javaClass.simpleName,
            )
            throw t
        }
    }

    suspend fun setAutoSend(reports: Boolean? = null, wearables: Boolean? = null) {
        val current = _state.value.pairedRecord ?: storage.load() ?: return
        val updated = current.copy(
            autoSendReports = reports ?: current.autoSendReports,
            autoSendWearables = wearables ?: current.autoSendWearables,
        )
        withContext(Dispatchers.IO) { storage.save(updated) }
        _state.value = _state.value.copy(pairedRecord = updated)
    }

    suspend fun syncIfAutoEnabled(): SyncRunResult? {
        val current = _state.value.pairedRecord ?: return null
        if (!vaultController.state.value.isUnlocked) return null
        if (!current.autoSendReports && !current.autoSendWearables) return null
        return runCatching {
            syncNow(forceAll = false, respectAutoToggles = true)
        }.getOrNull()
    }

    suspend fun syncNow(
        forceAll: Boolean = false,
        respectAutoToggles: Boolean = false,
    ): SyncRunResult {
        val current = _state.value.pairedRecord ?: storage.load()
            ?: throw IllegalStateException("Pair with Windows or Mac first.")
        if (!vaultController.state.value.isUnlocked) {
            throw IllegalStateException("Unlock the Android health vault before sending records.")
        }

        _state.value = _state.value.copy(isBusy = true, error = null)
        return try {
            val sendReports = !respectAutoToggles || current.autoSendReports
            val sendWearables = !respectAutoToggles || current.autoSendWearables

            val (reports, wearables) = vaultController.withUnlockedStore { store ->
                val reps = if (sendReports) FhirBundleExporter.exportAllReports(store) else emptyList()
                val wear = if (sendWearables) FhirBundleExporter.exportWearables(store) else null
                reps to wear
            }

            val updatedHashes = LinkedHashMap(current.sentReportHashes)
            var reportsSent = 0
            var reportsSkippedUnchanged = 0
            var obsSent = 0

            withContext(Dispatchers.IO) {
                for (rep in reports) {
                    if (!forceAll && updatedHashes[rep.reportId] == rep.contentHash) {
                        reportsSkippedUnchanged++
                        continue
                    }
                    val res = transport.pushRecord(current.endpoint, rep.reportId, rep.jsonBytes)
                    updatedHashes[rep.reportId] = rep.contentHash
                    reportsSent++
                    obsSent += res.stored
                }
            }

            var updatedWearHash = current.lastWearablesHash
            var wearableWeeksSent = 0
            var wearableSkipped = false
            if (wearables != null) {
                if (!forceAll && updatedWearHash == wearables.contentHash) {
                    wearableSkipped = true
                } else {
                    val res = withContext(Dispatchers.IO) {
                        transport.pushWearables(current.endpoint, wearables.jsonBytes)
                    }
                    updatedWearHash = wearables.contentHash
                    wearableWeeksSent = res.stored
                }
            }

            val status = withContext(Dispatchers.IO) {
                runCatching { transport.fetchStatus(current.endpoint) }.getOrNull()
            }

            val summary = buildString {
                append("Synced $reportsSent report(s) ($obsSent values)")
                if (reportsSkippedUnchanged > 0) append(", $reportsSkippedUnchanged unchanged")
                if (wearableWeeksSent > 0) append(", $wearableWeeksSent wearable week(s)")
                status?.let { append(" · desktop has ${it.observations} total") }
            }
            val updatedRecord = current.withSeal(status).copy(
                sentReportHashes = updatedHashes,
                lastWearablesHash = updatedWearHash,
                lastSyncedAtIso = Instant.now().toString(),
                lastSyncSummary = summary,
            )
            withContext(Dispatchers.IO) { storage.save(updatedRecord) }

            _state.value = SyncState(
                pairedRecord = updatedRecord,
                receiverStatus = status ?: _state.value.receiverStatus,
                isBusy = false,
                lastSyncSummary = summary,
                error = null,
            )
            vaultController.recordActivity(summary)

            SyncRunResult(
                reportsSent = reportsSent,
                reportsSkippedUnchanged = reportsSkippedUnchanged,
                observationsSent = obsSent,
                wearableWeeksSent = wearableWeeksSent,
                wearableSkippedUnchanged = wearableSkipped,
                receiverObservations = status?.observations,
            )
        } catch (t: Throwable) {
            if (t is CancellationException) {
                _state.value = _state.value.copy(isBusy = false)
                throw t
            }
            _state.value = _state.value.copy(
                isBusy = false,
                error = t.message ?: t.javaClass.simpleName,
            )
            throw t
        }
    }

    suspend fun forgetTarget() {
        withContext(Dispatchers.IO) {
            storage.forget()
        }
        _state.value = SyncState()
        if (vaultController.state.value.isUnlocked) {
            vaultController.recordActivity("Forgot paired desktop target")
        }
    }
}
