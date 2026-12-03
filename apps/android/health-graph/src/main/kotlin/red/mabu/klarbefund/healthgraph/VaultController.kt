package red.mabu.klarbefund.healthgraph

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import androidx.activity.ComponentActivity
import androidx.core.content.ContextCompat
import androidx.lifecycle.DefaultLifecycleObserver
import androidx.lifecycle.LifecycleOwner
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.asCoroutineDispatcher
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withContext
import java.io.Closeable
import java.util.concurrent.Executors

data class VaultState(
    val isUnlocked: Boolean = false,
    val isBusy: Boolean = false,
    val counts: GraphCountsSummary = GraphCountsSummary.EMPTY,
    val keyBackend: String = "Android Keystore",
    val biometricStatus: String = "",
    val biometricHardwareSupported: Boolean = false,
    val sealedExists: Boolean = false,
    val plainStoreExists: Boolean = false,
    val recentActivity: List<String> = emptyList(),
    val problem: String? = null,
)

/**
 * Coordinates biometric/PIN unlock, AES-256-GCM sealing (`VaultSeal`), Relate graph queries
 * (`HealthStore`), and automatic sealing on app background or screen lock.
 *
 * All Relate C FFI and file sealing work executes on a serialized single-thread dispatcher so
 * Compose UI stays responsive and lock/seal never races with graph mutations.
 *
 * The app keeps exactly one controller per process (it owns the Relate handle and the plaintext
 * `health.rl` while unlocked), so it must outlive any Activity. The Activity-bound unlock gate is
 * therefore attached and detached by the current Activity ([attachUnlockGate]/[detachUnlockGate]).
 * With [requireUnlockGate], unlocking is refused while no gate is attached.
 */
class VaultController(
    val paths: VaultPaths,
    private val keyProtector: KeyProtector = AndroidKeystoreProtector(),
    unlockGate: VaultUnlockGate? = null,
    private val sessionFactory: GraphSessionFactory = RelateGraphSessionFactory,
    private val requireUnlockGate: Boolean = false,
) : Closeable {
    @Volatile
    private var unlockGate: VaultUnlockGate? = unlockGate

    private val workerExecutor = Executors.newSingleThreadExecutor { r ->
        Thread(r, "Klarbefund-VaultStore").apply { isDaemon = true }
    }
    private val storeDispatcher: CoroutineDispatcher = workerExecutor.asCoroutineDispatcher()

    private var store: HealthStore? = null

    // The unwrapped graph key while unlocked (worker thread only). The Keystore wrapping key
    // requires an unlocked device, so sealing on ACTION_SCREEN_OFF must not need to unwrap
    // again; the plaintext health.rl is on disk for the same span anyway. Cleared on seal.
    private var sessionKey: ByteArray? = null
    private val activityLog = ArrayList<String>()

    @Volatile
    private var disposed = false

    private val _state = MutableStateFlow(snapshotInitialState())
    val state: StateFlow<VaultState> = _state.asStateFlow()

    private fun snapshotInitialState(): VaultState {
        val cap = unlockGate?.checkCapability()
        return VaultState(
            isUnlocked = false,
            counts = GraphCountsSummary.EMPTY,
            keyBackend = keyProtector.backendName,
            biometricStatus = cap?.statusText ?: "No unlock gate attached",
            biometricHardwareSupported = cap?.hardwareBacked ?: false,
            sealedExists = paths.sealedFile.exists(),
            plainStoreExists = paths.storeFile.exists(),
        )
    }

    /** Attaches the current Activity's unlock gate (replacing a previous one) and shows its status. */
    fun attachUnlockGate(gate: VaultUnlockGate) {
        unlockGate = gate
        val cap = runCatching { gate.checkCapability() }.getOrNull() ?: return
        _state.value = _state.value.copy(
            biometricStatus = cap.statusText,
            biometricHardwareSupported = cap.hardwareBacked,
        )
    }

    /** Detaches [gate] if it is still the attached one (a newer Activity may already have replaced it). */
    fun detachUnlockGate(gate: VaultUnlockGate) {
        if (unlockGate === gate) {
            unlockGate = null
        }
    }

    suspend fun refreshStatusOnly() = withContext(storeDispatcher) {
        val cap = unlockGate?.checkCapability()
        publishLockedOrUnlocked(
            biometricStatus = cap?.statusText ?: _state.value.biometricStatus,
            biometricHardware = cap?.hardwareBacked ?: _state.value.biometricHardwareSupported,
            problem = null,
        )
    }

    suspend fun unlockAndOpen(
        reason: String = "Open encrypted health graph",
        bypassGate: Boolean = false,
    ): Boolean {
        if (disposed) return false

        val gate = unlockGate
        if (gate == null && requireUnlockGate && !bypassGate) {
            _state.value = _state.value.copy(
                isBusy = false,
                problem = "Open Klarbefund to unlock the health vault.",
            )
            return false
        }
        val cap = gate?.checkCapability()
        _state.value = _state.value.copy(
            isBusy = true,
            problem = null,
            biometricStatus = cap?.statusText ?: _state.value.biometricStatus,
            biometricHardwareSupported = cap?.hardwareBacked ?: false,
        )

        var gateStatus = cap?.statusText ?: "Unlocked"
        var gateHardware = cap?.hardwareBacked ?: false

        if (!bypassGate && gate != null) {
            val attempt = gate.verifyUnlock(reason)
            gateStatus = attempt.statusText
            gateHardware = attempt.hardwareBacked
            if (!attempt.succeeded) {
                _state.value = _state.value.copy(
                    isUnlocked = false,
                    isBusy = false,
                    biometricStatus = gateStatus,
                    biometricHardwareSupported = gateHardware,
                    problem = gateStatus,
                )
                return false
            }
        }

        return withContext(storeDispatcher) {
            runCatching {
                paths.ensureBaseDir()
                val key = sessionKey
                    ?: VaultSeal.loadOrCreateKey(paths.wrappedKeyFile, keyProtector).also { sessionKey = it }
                VaultSeal.openWithKey(paths.sealedFile, paths.storeFile, key)

                val opened = store ?: HealthStore.open(
                    path = paths.storeFile.path,
                    readOnly = false,
                    factory = sessionFactory,
                ).also {
                    it.initSchema()
                    it.seedKnowledge()
                    it.seedProtocols()
                    store = it
                }

                appendActivity("Vault unlocked (${keyProtector.backendName})")
                val summary = opened.countsSummary()
                publish(
                    isUnlocked = true,
                    isBusy = false,
                    counts = summary,
                    biometricStatus = gateStatus,
                    biometricHardware = gateHardware,
                    problem = null,
                )
                true
            }.getOrElse { err ->
                runCatching { store?.close() }
                store = null
                if (!paths.storeFile.exists()) {
                    clearSessionKey()
                }
                publish(
                    isUnlocked = false,
                    isBusy = false,
                    counts = GraphCountsSummary.EMPTY,
                    biometricStatus = gateStatus,
                    biometricHardware = gateHardware,
                    problem = err.message ?: err.javaClass.simpleName,
                )
                false
            }
        }
    }

    suspend fun receiveReportJson(jsonBytes: ByteArray, reportId: String? = null): ParsedReport =
        withContext(storeDispatcher) {
            val s = store ?: throw HealthGraphException("Vault is locked.")
            val bundle = FhirParser.loadBundle(jsonBytes)
            val (stored, parsed) = s.receiveReport(bundle, reportId)
            appendActivity("Imported ${parsed.reportId}: $stored observations (${parsed.hubReady} hub-ready)")
            publishCounts(s)
            parsed
        }

    suspend fun receiveWearablesJson(jsonBytes: ByteArray): Pair<Int, List<SkippedItem>> =
        withContext(storeDispatcher) {
            val s = store ?: throw HealthGraphException("Vault is locked.")
            val bundle = FhirParser.loadBundle(jsonBytes)
            val res = s.receiveWearables(bundle)
            appendActivity("Imported ${res.first} wearable weekly metrics (${res.second.size} skipped)")
            publishCounts(s)
            res
        }

    suspend fun queryObjects(cypher: String, params: Map<String, Any?>? = null): List<Map<String, Any?>> =
        withContext(storeDispatcher) {
            val s = store ?: throw HealthGraphException("Vault is locked.")
            s.queryObjects(cypher, params)
        }

    suspend fun runNamedQuery(queryName: String, params: Map<String, Any?>? = null): List<Map<String, Any?>> =
        withContext(storeDispatcher) {
            val s = store ?: throw HealthGraphException("Vault is locked.")
            s.run(queryName, params)
        }

    suspend fun <T> withUnlockedStore(block: (HealthStore) -> T): T =
        withContext(storeDispatcher) {
            val s = store ?: throw HealthGraphException("Vault is locked.")
            block(s)
        }

    suspend fun recordActivity(entry: String) =
        withContext(storeDispatcher) {
            appendActivity(entry)
            val s = store
            publishCounts(s)
        }

    suspend fun lockAndSeal() {
        if (disposed) return
        withContext(storeDispatcher) {
            lockAndSealOnWorker()
        }
    }

    fun lockAndSealBlocking() {
        if (disposed) return
        runBlocking(storeDispatcher) {
            lockAndSealOnWorker()
        }
    }

    private fun lockAndSealOnWorker() {
        val current = store
        if (current != null) {
            runCatching { current.checkpoint() }
            runCatching { current.close() }
            store = null
        }

        if (paths.storeFile.exists()) {
            runCatching {
                val key = sessionKey
                if (key != null) {
                    VaultSeal.closeWithKey(paths.storeFile, paths.sealedFile, key)
                } else {
                    VaultSeal.close(paths.storeFile, paths.sealedFile, paths.wrappedKeyFile, keyProtector)
                }
                appendActivity("Vault sealed (${keyProtector.backendName})")
            }.onFailure { err ->
                publish(
                    isUnlocked = false,
                    isBusy = false,
                    counts = GraphCountsSummary.EMPTY,
                    biometricStatus = _state.value.biometricStatus,
                    biometricHardware = _state.value.biometricHardwareSupported,
                    problem = "Seal error: ${err.message}",
                )
                return
            }
        }
        clearSessionKey()
        paths.cleanupTransientDirs()
        publish(
            isUnlocked = false,
            isBusy = false,
            counts = GraphCountsSummary.EMPTY,
            biometricStatus = _state.value.biometricStatus,
            biometricHardware = _state.value.biometricHardwareSupported,
            problem = null,
        )
    }

    private fun clearSessionKey() {
        sessionKey?.let { java.util.Arrays.fill(it, 0) }
        sessionKey = null
    }

    private fun publishCounts(s: HealthStore?) {
        val summary = s?.countsSummary() ?: _state.value.counts
        publish(
            isUnlocked = s != null,
            isBusy = false,
            counts = summary,
            biometricStatus = _state.value.biometricStatus,
            biometricHardware = _state.value.biometricHardwareSupported,
            problem = null,
        )
    }

    private fun publishLockedOrUnlocked(
        biometricStatus: String,
        biometricHardware: Boolean,
        problem: String?,
    ) {
        val s = store
        val counts = if (s != null) runCatching { s.countsSummary() }.getOrDefault(_state.value.counts) else GraphCountsSummary.EMPTY
        publish(
            isUnlocked = s != null,
            isBusy = false,
            counts = counts,
            biometricStatus = biometricStatus,
            biometricHardware = biometricHardware,
            problem = problem,
        )
    }

    private fun publish(
        isUnlocked: Boolean,
        isBusy: Boolean,
        counts: GraphCountsSummary,
        biometricStatus: String,
        biometricHardware: Boolean,
        problem: String?,
    ) {
        _state.value = VaultState(
            isUnlocked = isUnlocked,
            isBusy = isBusy,
            counts = counts,
            keyBackend = keyProtector.backendName,
            biometricStatus = biometricStatus,
            biometricHardwareSupported = biometricHardware,
            sealedExists = paths.sealedFile.exists(),
            plainStoreExists = paths.storeFile.exists(),
            recentActivity = synchronized(activityLog) { activityLog.toList() },
            problem = problem,
        )
    }

    private fun appendActivity(entry: String) {
        synchronized(activityLog) {
            activityLog.add(0, entry)
            while (activityLog.size > 25) {
                activityLog.removeAt(activityLog.lastIndex)
            }
        }
    }

    override fun close() {
        if (disposed) return
        lockAndSealBlocking()
        disposed = true
        workerExecutor.shutdown()
    }
}

/**
 * Automatically seals `health.rl` -> `health.rl.sealed` when the activity backgrounds or is destroyed
 * (excluding configuration changes like screen rotation, which keep the process-wide controller
 * unlocked for the recreated Activity) or when the device screen locks (`ACTION_SCREEN_OFF`).
 */
class VaultLifecycleObserver(
    private val activity: ComponentActivity,
    private val controller: VaultController,
) : DefaultLifecycleObserver {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private var receiverRegistered = false

    private val screenOffReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context?, intent: Intent?) {
            if (intent?.action == Intent.ACTION_SCREEN_OFF) {
                scope.launch { controller.lockAndSeal() }
            }
        }
    }

    override fun onCreate(owner: LifecycleOwner) {
        if (!receiverRegistered) {
            ContextCompat.registerReceiver(
                activity,
                screenOffReceiver,
                IntentFilter(Intent.ACTION_SCREEN_OFF),
                ContextCompat.RECEIVER_NOT_EXPORTED,
            )
            receiverRegistered = true
        }
    }

    override fun onStop(owner: LifecycleOwner) {
        if (!activity.isChangingConfigurations && controller.state.value.isUnlocked) {
            scope.launch { controller.lockAndSeal() }
        }
    }

    override fun onDestroy(owner: LifecycleOwner) {
        if (receiverRegistered) {
            runCatching { activity.unregisterReceiver(screenOffReceiver) }
            receiverRegistered = false
        }
        // Any destroy that is not a configuration change (finish, or the system dropping the
        // Activity) seals now: a seal launched in onStop may be cancelled with this scope.
        if (!activity.isChangingConfigurations) {
            controller.lockAndSealBlocking()
        }
        scope.cancel()
    }
}
