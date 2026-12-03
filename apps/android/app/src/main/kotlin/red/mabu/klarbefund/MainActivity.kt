package red.mabu.klarbefund

import android.content.Intent
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.launch
import red.mabu.klarbefund.healthgraph.AndroidKeystoreProtector
import red.mabu.klarbefund.healthgraph.BiometricUnlockGate
import red.mabu.klarbefund.healthgraph.VaultController
import red.mabu.klarbefund.healthgraph.VaultLifecycleObserver
import red.mabu.klarbefund.healthgraph.VaultPaths
import red.mabu.klarbefund.healthgraph.VaultState
import red.mabu.klarbefund.sync.PairingStorage
import red.mabu.klarbefund.sync.SyncManager
import red.mabu.klarbefund.sync.SyncState
import java.io.File

class MainActivity : ComponentActivity() {
    private lateinit var vaultController: VaultController
    private lateinit var syncManager: SyncManager
    private val pendingDeepLink = MutableStateFlow<String?>(null)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        val paths = VaultPaths(File(filesDir, "health-vault"))
        val keyProtector = AndroidKeystoreProtector()
        val gate = BiometricUnlockGate(this)
        vaultController = VaultController(
            paths = paths,
            keyProtector = keyProtector,
            unlockGate = gate,
        )
        syncManager = SyncManager(
            vaultController = vaultController,
            storage = PairingStorage(paths.pairingDir, keyProtector),
        )
        lifecycle.addObserver(VaultLifecycleObserver(this, vaultController))
        capturePairingIntent(intent)

        setContent {
            MaterialTheme {
                val vaultState by vaultController.state.collectAsState()
                val syncState by syncManager.state.collectAsState()

                LaunchedEffect(Unit) {
                    pendingDeepLink.collect { uri ->
                        if (uri != null) {
                            pendingDeepLink.value = null
                            runCatching { syncManager.pairWithLink(uri) }
                        }
                    }
                }

                KlarbefundDashboardScreen(
                    vaultState = vaultState,
                    syncState = syncState,
                    onUnlock = { vaultController.unlockAndOpen("Open encrypted Klarbefund Relate graph") },
                    onLoadSyntheticFixtures = { loadSyntheticDemoData() },
                    onLockAndSeal = { vaultController.lockAndSeal() },
                    onPairWithLink = { link -> syncManager.pairWithLink(link) },
                    onRefreshStatus = { syncManager.refreshStatus() },
                    onToggleAutoReports = { enabled -> syncManager.setAutoSend(reports = enabled) },
                    onToggleAutoWearables = { enabled -> syncManager.setAutoSend(wearables = enabled) },
                    onSyncNow = { syncManager.syncNow(forceAll = false) },
                    onForgetPair = { syncManager.forgetTarget() },
                    onImportReportJson = { bytes, label ->
                        val parsed = vaultController.receiveReportJson(bytes)
                        vaultController.recordActivity("Imported $label (${parsed.observations.size} obs)")
                        val syncRes = runCatching { syncManager.syncIfAutoEnabled() }.getOrNull()
                        val syncSuffix = syncRes?.let { " · Synced ${it.reportsSent} reports" }.orEmpty()
                        "Saved $label: ${parsed.observations.size} observations (${parsed.unmapped.size} unmapped)$syncSuffix"
                    },
                    onImportWearablesJson = { bytes, label ->
                        val (count, skipped) = vaultController.receiveWearablesJson(bytes)
                        vaultController.recordActivity("Imported $label ($count weeks)")
                        val syncRes = runCatching { syncManager.syncIfAutoEnabled() }.getOrNull()
                        val syncSuffix = syncRes?.let { " · Synced ${it.wearableWeeksSent} wearable weeks" }.orEmpty()
                        "Saved $label: $count weekly rows (${skipped.size} skipped)$syncSuffix"
                    },
                )
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        capturePairingIntent(intent)
    }

    private fun capturePairingIntent(intent: Intent?) {
        val data = intent?.dataString ?: return
        if (data.startsWith("klarbefund://relate", ignoreCase = true)) {
            pendingDeepLink.value = data
        }
    }

    private suspend fun loadSyntheticDemoData() {
        val assetManager = applicationContext.assets
        val fhirFiles = assetManager.list("fixtures/fhir")
            ?.filter { it.endsWith(".json") }
            ?.sorted()
            .orEmpty()
        for (fileName in fhirFiles) {
            assetManager.open("fixtures/fhir/$fileName").use { stream ->
                vaultController.receiveReportJson(stream.readBytes())
            }
        }
        assetManager.open("fixtures/apple-health-weekly.json").use { stream ->
            vaultController.receiveWearablesJson(stream.readBytes())
        }
        syncManager.syncIfAutoEnabled()
    }

    override fun onDestroy() {
        if (isFinishing && ::vaultController.isInitialized) {
            vaultController.close()
        }
        super.onDestroy()
    }
}

@Composable
private fun KlarbefundDashboardScreen(
    vaultState: VaultState,
    syncState: SyncState,
    onUnlock: suspend () -> Boolean,
    onLoadSyntheticFixtures: suspend () -> Unit,
    onLockAndSeal: suspend () -> Unit,
    onPairWithLink: suspend (String) -> Any,
    onRefreshStatus: suspend () -> Any,
    onToggleAutoReports: suspend (Boolean) -> Unit,
    onToggleAutoWearables: suspend (Boolean) -> Unit,
    onSyncNow: suspend () -> Any,
    onForgetPair: suspend () -> Unit,
    onImportReportJson: suspend (ByteArray, String) -> String,
    onImportWearablesJson: suspend (ByteArray, String) -> String,
) {
    val scope = rememberCoroutineScope()
    var pastedLink by remember { mutableStateOf("") }
    var showScanner by remember { mutableStateOf(false) }
    var localPairingError by remember { mutableStateOf<String?>(null) }
    var ingestBusy by remember { mutableStateOf(false) }
    var ingestStatus by remember { mutableStateOf<String?>(null) }

    if (showScanner) {
        QrScannerDialog(
            onScannedPairingLink = { scanned ->
                showScanner = false
                pastedLink = scanned
                localPairingError = null
                scope.launch {
                    runCatching { onPairWithLink(scanned) }
                        .onFailure { localPairingError = it.message }
                }
            },
            onDismiss = { showScanner = false },
        )
    }

    Scaffold { padding ->
        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(padding)
                .padding(20.dp)
                .verticalScroll(rememberScrollState()),
            verticalArrangement = Arrangement.spacedBy(14.dp),
        ) {
            Text(
                text = "Klarbefund for Android",
                style = MaterialTheme.typography.headlineSmall,
                fontWeight = FontWeight.SemiBold,
            )

            // 1. Vault Card
            Card(
                modifier = Modifier.fillMaxWidth(),
                colors = CardDefaults.cardColors(
                    containerColor = if (vaultState.isUnlocked) {
                        MaterialTheme.colorScheme.primaryContainer
                    } else {
                        MaterialTheme.colorScheme.surfaceVariant
                    },
                ),
            ) {
                Column(modifier = Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    Text(
                        text = if (vaultState.isUnlocked) "Encrypted Vault: UNLOCKED" else "Encrypted Vault: SEALED",
                        style = MaterialTheme.typography.titleMedium,
                        fontWeight = FontWeight.Medium,
                    )
                    Text("Key protection: ${vaultState.keyBackend}", style = MaterialTheme.typography.bodySmall)
                    Text("Unlock gate: ${vaultState.biometricStatus}", style = MaterialTheme.typography.bodySmall)
                    Text(
                        "Disk state: sealed=${vaultState.sealedExists}, openStore=${vaultState.plainStoreExists}",
                        style = MaterialTheme.typography.bodySmall,
                    )
                    vaultState.problem?.let { err ->
                        Text(err, color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.bodySmall)
                    }
                }
            }

            if (!vaultState.isUnlocked) {
                Button(
                    onClick = { scope.launch { onUnlock() } },
                    enabled = !vaultState.isBusy,
                    modifier = Modifier.fillMaxWidth(),
                ) {
                    Text(if (vaultState.isBusy) "Unlocking..." else "Unlock Health Vault")
                }
            } else {
                Card(modifier = Modifier.fillMaxWidth()) {
                    Column(modifier = Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                        Text("Local Relate Health Graph", style = MaterialTheme.typography.titleMedium)
                        val c = vaultState.counts
                        Text("Patients: ${c.patients}  ·  Reports: ${c.reports}")
                        Text("Lab values: ${c.values}  ·  Wearable weeks: ${c.weeks}")
                        Text("OMOP measurements: ${c.measurements}  ·  LOINC codes: ${c.loincCodes}")
                        Text("Knowledge risks: ${c.risks}  ·  Studies: ${c.studies}  ·  Ranges: ${c.ranges}")
                    }
                }

                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    Button(
                        onClick = { scope.launch { onLoadSyntheticFixtures() } },
                        enabled = !vaultState.isBusy && !syncState.isBusy,
                        modifier = Modifier.weight(1f),
                    ) {
                        Text("Load Synthetic Demo")
                    }
                    OutlinedButton(
                        onClick = { scope.launch { onLockAndSeal() } },
                        enabled = !vaultState.isBusy,
                        modifier = Modifier.weight(1f),
                    ) {
                        Text("Lock & Seal")
                    }
                }
            }

            // 2. Pair & Pinned-TLS Sync Card
            Card(modifier = Modifier.fillMaxWidth()) {
                Column(modifier = Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    Text("Desktop Pairing & Sync (Pinned TLS)", style = MaterialTheme.typography.titleMedium)
                    val record = syncState.pairedRecord
                    if (record == null) {
                        Text(
                            "Scan the QR code in Klarbefund for Windows / Mac or paste its klarbefund://relate link.",
                            style = MaterialTheme.typography.bodySmall,
                        )
                        Button(
                            onClick = { showScanner = true },
                            enabled = !syncState.isBusy,
                            modifier = Modifier.fillMaxWidth(),
                        ) {
                            Text("Scan QR Code")
                        }
                        OutlinedTextField(
                            value = pastedLink,
                            onValueChange = {
                                pastedLink = it
                                localPairingError = null
                            },
                            label = { Text("klarbefund://relate?... link") },
                            singleLine = true,
                            modifier = Modifier.fillMaxWidth(),
                        )
                        OutlinedButton(
                            onClick = {
                                localPairingError = null
                                scope.launch {
                                    runCatching { onPairWithLink(pastedLink) }
                                        .onSuccess { pastedLink = "" }
                                        .onFailure { localPairingError = it.message }
                                }
                            },
                            enabled = pastedLink.isNotBlank() && !syncState.isBusy,
                            modifier = Modifier.fillMaxWidth(),
                        ) {
                            Text(if (syncState.isBusy) "Pairing..." else "Pair with Link")
                        }
                    } else {
                        Text("Target: ${record.endpoint.name} (${record.endpoint.url})")
                        Text(
                            "Pinned SHA-256: ${record.endpoint.shortFingerprint()}  ·  Store: ${record.endpoint.store}",
                            style = MaterialTheme.typography.bodySmall,
                        )
                        syncState.receiverStatus?.let { st ->
                            Text(
                                "Desktop store observations: ${st.observations}",
                                style = MaterialTheme.typography.bodySmall,
                            )
                        }
                        syncState.lastSyncSummary?.let { msg ->
                            Text(msg, style = MaterialTheme.typography.bodySmall)
                        }

                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.SpaceBetween,
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Text("Auto-send lab reports", style = MaterialTheme.typography.bodyMedium)
                            Switch(
                                checked = record.autoSendReports,
                                onCheckedChange = { scope.launch { onToggleAutoReports(it) } },
                            )
                        }
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.SpaceBetween,
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Text("Auto-send wearable metrics", style = MaterialTheme.typography.bodyMedium)
                            Switch(
                                checked = record.autoSendWearables,
                                onCheckedChange = { scope.launch { onToggleAutoWearables(it) } },
                            )
                        }

                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.spacedBy(10.dp),
                        ) {
                            Button(
                                onClick = {
                                    localPairingError = null
                                    scope.launch {
                                        runCatching { onSyncNow() }
                                            .onFailure { localPairingError = it.message }
                                    }
                                },
                                enabled = vaultState.isUnlocked && !syncState.isBusy,
                                modifier = Modifier.weight(1f),
                            ) {
                                Text(if (syncState.isBusy) "Sending..." else "Send Everything Now")
                            }
                            OutlinedButton(
                                onClick = {
                                    localPairingError = null
                                    scope.launch {
                                        runCatching { onRefreshStatus() }
                                            .onFailure { localPairingError = it.message }
                                    }
                                },
                                enabled = !syncState.isBusy,
                                modifier = Modifier.weight(0.6f),
                            ) {
                                Text("Check")
                            }
                        }
                        OutlinedButton(
                            onClick = { scope.launch { onForgetPair() } },
                            enabled = !syncState.isBusy,
                            modifier = Modifier.fillMaxWidth(),
                        ) {
                            Text("Forget Desktop")
                        }
                    }

                    (localPairingError ?: syncState.error)?.let { err ->
                        Text(err, color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.bodySmall)
                    }
                }
            }

            ingestStatus?.let { status ->
                Text(
                    text = status,
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.primary,
                )
            }

            Step9IngestSection(
                busy = ingestBusy || syncState.isBusy,
                unlocked = vaultState.isUnlocked,
                onSetBusy = { ingestBusy = it },
                onStatusMessage = { ingestStatus = it },
                onImportReportJson = { bytes, label ->
                    ingestStatus = onImportReportJson(bytes, label)
                },
                onImportWearablesJson = { bytes, label ->
                    ingestStatus = onImportWearablesJson(bytes, label)
                },
            )

            if (vaultState.recentActivity.isNotEmpty()) {
                Spacer(modifier = Modifier.height(4.dp))
                Card(modifier = Modifier.fillMaxWidth()) {
                    Column(modifier = Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                        Text("Recent Vault Activity", style = MaterialTheme.typography.titleSmall)
                        vaultState.recentActivity.take(6).forEach { line ->
                            Text("• $line", style = MaterialTheme.typography.bodySmall)
                        }
                    }
                }
            }
        }
    }
}
