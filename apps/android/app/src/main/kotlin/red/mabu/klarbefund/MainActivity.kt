package red.mabu.klarbefund

import android.content.Intent
import android.os.Bundle
import android.view.WindowManager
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
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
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
import kotlinx.coroutines.launch
import red.mabu.klarbefund.healthgraph.BiometricUnlockGate
import red.mabu.klarbefund.healthgraph.VaultController
import red.mabu.klarbefund.healthgraph.VaultLifecycleObserver
import red.mabu.klarbefund.healthgraph.VaultState
import red.mabu.klarbefund.sync.KeyExchange
import red.mabu.klarbefund.sync.PairingPreview
import red.mabu.klarbefund.sync.SyncManager
import red.mabu.klarbefund.sync.SyncState

class MainActivity : ComponentActivity() {
    private lateinit var vaultController: VaultController
    private lateinit var syncManager: SyncManager
    private lateinit var unlockGate: BiometricUnlockGate

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        // Health values must not show in Recents thumbnails, screenshots or screen recordings.
        // Compose dialogs inherit the flag (SecureFlagPolicy.Inherit is their default).
        window.setFlags(
            WindowManager.LayoutParams.FLAG_SECURE,
            WindowManager.LayoutParams.FLAG_SECURE,
        )

        // One controller and sync manager per process (see KlarbefundApplication): a rotation
        // or theme change reuses them; only the Activity-bound unlock gate is per Activity.
        val app = application as KlarbefundApplication
        vaultController = app.vaultController
        syncManager = app.syncManager
        unlockGate = BiometricUnlockGate(this)
        vaultController.attachUnlockGate(unlockGate)
        lifecycle.addObserver(VaultLifecycleObserver(this, vaultController))
        // A recreated Activity (rotation) gets the same launch intent again: offer its link once.
        if (savedInstanceState == null) {
            capturePairingIntent(intent)
        }

        setContent {
            MaterialTheme {
                val vaultState by vaultController.state.collectAsState()
                val syncState by syncManager.state.collectAsState()
                val pendingLink by syncManager.pendingLink.collectAsState()

                KlarbefundDashboardScreen(
                    vaultState = vaultState,
                    syncState = syncState,
                    pendingLink = pendingLink,
                    onUnlock = { vaultController.unlockAndOpen("Open encrypted Klarbefund Relate graph") },
                    onLoadSyntheticFixtures = { loadSyntheticDemoData() },
                    onLockAndSeal = { vaultController.lockAndSeal() },
                    onOfferLink = { link -> syncManager.offerPairingLink(link) },
                    onPreviewLink = { link -> syncManager.previewLink(link) },
                    onConfirmPairing = { preview -> syncManager.confirmPairing(preview) },
                    onDismissPendingLink = { syncManager.dismissPendingLink() },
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

    /**
     * A klarbefund://relate link can come from any web page (the filter is BROWSABLE), so it is
     * only offered: the person sees the receiver and confirms, with the vault unlocked.
     */
    private fun capturePairingIntent(intent: Intent?) {
        val data = intent?.dataString ?: return
        if (data.startsWith("klarbefund://relate", ignoreCase = true)) {
            syncManager.offerPairingLink(data)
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
        // The process-wide controller stays; VaultLifecycleObserver has sealed it unless this
        // is a configuration change. Only drop this Activity's gate.
        if (::unlockGate.isInitialized) {
            vaultController.detachUnlockGate(unlockGate)
        }
        super.onDestroy()
    }
}

@Composable
private fun KlarbefundDashboardScreen(
    vaultState: VaultState,
    syncState: SyncState,
    pendingLink: String?,
    onUnlock: suspend () -> Boolean,
    onLoadSyntheticFixtures: suspend () -> Unit,
    onLockAndSeal: suspend () -> Unit,
    onOfferLink: (String) -> Unit,
    onPreviewLink: (String) -> PairingPreview,
    onConfirmPairing: suspend (PairingPreview) -> Any,
    onDismissPendingLink: () -> Unit,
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
                onOfferLink(scanned)
            },
            onDismiss = { showScanner = false },
        )
    }

    // Every link (deep link, scan, paste) is parsed first and paired only after the person
    // confirms the receiver it names, and only while the vault is unlocked.
    val pendingPreview = remember(pendingLink, syncState.pairedRecord?.endpoint) {
        pendingLink?.let { link -> runCatching { onPreviewLink(link) } }
    }
    LaunchedEffect(pendingPreview) {
        pendingPreview?.exceptionOrNull()?.let { err ->
            localPairingError = err.message ?: "Invalid pairing link."
            onDismissPendingLink()
        }
    }
    val confirmable = pendingPreview?.getOrNull()
    if (confirmable != null && vaultState.isUnlocked) {
        PairingConfirmDialog(
            preview = confirmable,
            onConfirm = {
                onDismissPendingLink()
                localPairingError = null
                scope.launch {
                    runCatching { onConfirmPairing(confirmable) }
                        .onSuccess { pastedLink = "" }
                        .onFailure { localPairingError = it.message }
                }
            },
            onCancel = onDismissPendingLink,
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
                    if (confirmable != null && !vaultState.isUnlocked) {
                        Text(
                            "A pairing link for ${confirmable.endpoint.url} is waiting. " +
                                "Unlock the health vault to review it.",
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.primary,
                        )
                        OutlinedButton(
                            onClick = onDismissPendingLink,
                            modifier = Modifier.fillMaxWidth(),
                        ) {
                            Text("Discard Link")
                        }
                    }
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
                                onOfferLink(pastedLink)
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
                            st.keyExchange?.let { KeyExchangeNote(it) }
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

/** Issue #75: a transfer without ML-KEM goes on, but the person sees it and which side is missing it. */
@Composable
private fun KeyExchangeNote(keyExchange: KeyExchange) {
    Text(
        text = when (keyExchange) {
            KeyExchange.ML_KEM -> "Key exchange with the new NIST standard (ML-KEM)."
            KeyExchange.PHONE_WITHOUT_ML_KEM ->
                "Key exchange without the new NIST standard (ML-KEM): this phone's Android does not " +
                    "offer it. Sending still works. Install Android and Google Play system updates when you can."
            KeyExchange.COMPUTER_WITHOUT_ML_KEM ->
                "Key exchange without the new NIST standard (ML-KEM): your computer does not offer it. " +
                    "Sending still works. Klarbefund on the computer shows how to change that."
        },
        color = if (keyExchange == KeyExchange.ML_KEM) {
            MaterialTheme.colorScheme.onSurfaceVariant
        } else {
            MaterialTheme.colorScheme.tertiary
        },
        style = MaterialTheme.typography.bodySmall,
    )
}

@Composable
private fun PairingConfirmDialog(
    preview: PairingPreview,
    onConfirm: () -> Unit,
    onCancel: () -> Unit,
) {
    val target = preview.endpoint
    val current = preview.current
    AlertDialog(
        onDismissRequest = onCancel,
        title = {
            Text(
                when {
                    preview.replacesExisting -> "Replace paired desktop?"
                    preview.sameReceiver -> "Pair again with this desktop?"
                    else -> "Pair with this desktop?"
                },
            )
        },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Text("Address: ${target.url}")
                Text("Certificate: ${target.shortFingerprint()}")
                Text("Name in link: ${target.name}", style = MaterialTheme.typography.bodySmall)
                if (preview.replacesExisting && current != null) {
                    Text(
                        "This replaces your current pairing with ${current.name} " +
                            "(${current.url}, ${current.shortFingerprint()}). " +
                            "Automatic sending starts off for the new desktop.",
                        color = MaterialTheme.colorScheme.error,
                    )
                }
                Text(
                    "Confirm only if the address and certificate match what Klarbefund shows on your computer.",
                    style = MaterialTheme.typography.bodySmall,
                )
            }
        },
        confirmButton = {
            TextButton(onClick = onConfirm) {
                Text(if (preview.replacesExisting) "Replace" else "Pair")
            }
        },
        dismissButton = {
            TextButton(onClick = onCancel) {
                Text("Cancel")
            }
        },
    )
}
