package red.mabu.klarbefund

import android.net.Uri
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.core.content.FileProvider
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.launch
import red.mabu.klarbefund.ingest.DocumentImportOutcome
import red.mabu.klarbefund.ingest.HealthConnectAvailability
import red.mabu.klarbefund.ingest.HealthConnectReader
import red.mabu.klarbefund.ingest.HealthConnectStatus
import red.mabu.klarbefund.ingest.LabReportOcrParser
import red.mabu.klarbefund.ingest.OcrDraftReport
import red.mabu.klarbefund.ingest.OnDeviceReportScanner
import java.io.File
import java.time.Instant

/**
 * Step 9 Compose cards for offline lab report OCR/PDF/JSON ingestion (with
 * mandatory patient review sheet before persistence) and read-only Android
 * Health Connect weekly wearable sync.
 */
@Composable
fun Step9IngestSection(
    busy: Boolean,
    unlocked: Boolean,
    onSetBusy: (Boolean) -> Unit,
    onStatusMessage: (String) -> Unit,
    onImportReportJson: suspend (ByteArray, String) -> Unit,
    onImportWearablesJson: suspend (ByteArray, String) -> Unit,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val scanner = remember { OnDeviceReportScanner() }

    var pendingDraft by remember { mutableStateOf<OcrDraftReport?>(null) }
    var showPasteDialog by remember { mutableStateOf(false) }
    var pendingCaptureFile by remember { mutableStateOf<File?>(null) }
    var pendingCaptureUri by remember { mutableStateOf<Uri?>(null) }
    var hcStatus by remember {
        mutableStateOf(
            HealthConnectStatus(
                availability = HealthConnectReader.getAvailability(context),
                grantedCount = 0,
                totalPermissions = HealthConnectReader.READ_PERMISSIONS.size,
            ),
        )
    }

    suspend fun refreshHealthConnectStatus() {
        hcStatus = HealthConnectReader.getStatus(context)
    }

    LaunchedEffect(unlocked) {
        if (unlocked) {
            refreshHealthConnectStatus()
        }
    }

    fun handleUri(uri: Uri) {
        scope.launch {
            onSetBusy(true)
            try {
                when (val outcome = scanner.importUri(context, uri)) {
                    is DocumentImportOutcome.FhirReportJson -> {
                        onImportReportJson(outcome.rawJson, "FHIR JSON ${outcome.displayTitle}")
                    }
                    is DocumentImportOutcome.WearablesJson -> {
                        onImportWearablesJson(outcome.rawJson, "Wearables JSON ${outcome.displayTitle}")
                    }
                    is DocumentImportOutcome.OcrDraft -> {
                        pendingDraft = outcome.draft
                        onStatusMessage(
                            "Offline OCR parsed ${outcome.draft.observations.size} rows from ${outcome.draft.documentTitle ?: "document"}; awaiting verification.",
                        )
                    }
                }
            } catch (c: CancellationException) {
                throw c
            } catch (t: Throwable) {
                onStatusMessage("Document scan/import failed: ${t.message ?: t.javaClass.simpleName}")
            } finally {
                onSetBusy(false)
            }
        }
    }

    val openDocumentLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.OpenDocument(),
    ) { uri ->
        if (uri != null) {
            handleUri(uri)
        }
    }

    val takePictureLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.TakePicture(),
    ) { saved ->
        val file = pendingCaptureFile
        val uri = pendingCaptureUri
        if (saved && uri != null) {
            scope.launch {
                onSetBusy(true)
                try {
                    val outcome = scanner.importUri(context, uri)
                    if (outcome is DocumentImportOutcome.OcrDraft) {
                        pendingDraft = outcome.draft
                        onStatusMessage(
                            "Offline OCR extracted ${outcome.draft.observations.size} lines from photo; review before saving.",
                        )
                    }
                } catch (c: CancellationException) {
                    throw c
                } catch (t: Throwable) {
                    onStatusMessage("Photo OCR failed: ${t.message ?: t.javaClass.simpleName}")
                } finally {
                    file?.delete()
                    pendingCaptureFile = null
                    pendingCaptureUri = null
                    onSetBusy(false)
                }
            }
        } else {
            file?.delete()
            pendingCaptureFile = null
            pendingCaptureUri = null
        }
    }

    val hcPermissionLauncher = rememberLauncherForActivityResult(
        contract = HealthConnectReader.permissionRequestContract(),
    ) { granted ->
        scope.launch {
            refreshHealthConnectStatus()
            val count = granted.count { it in HealthConnectReader.READ_PERMISSIONS }
            onStatusMessage("Health Connect permissions granted: $count / ${HealthConnectReader.READ_PERMISSIONS.size}")
        }
    }

    Card(modifier = Modifier.fillMaxWidth()) {
        Column(
            modifier = Modifier.padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            Text(
                text = "Lab Report Scanner & Import (Offline)",
                style = MaterialTheme.typography.titleMedium,
                fontWeight = FontWeight.SemiBold,
            )
            Text(
                text = "On-device ML Kit OCR + PdfRenderer + FHIR JSON import. Scanned lines open for manual verification before saving into your vault.",
                style = MaterialTheme.typography.bodySmall,
            )
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                Button(
                    onClick = {
                        val scanDir = File(context.cacheDir, "scans").apply { mkdirs() }
                        val photoFile = File(scanDir, "lab-${System.currentTimeMillis()}.jpg")
                        val uri = FileProvider.getUriForFile(
                            context,
                            "${context.packageName}.fileprovider",
                            photoFile,
                        )
                        pendingCaptureFile = photoFile
                        pendingCaptureUri = uri
                        takePictureLauncher.launch(uri)
                    },
                    enabled = unlocked && !busy,
                    modifier = Modifier.weight(1f),
                ) {
                    Text("Scan Photo")
                }
                OutlinedButton(
                    onClick = {
                        openDocumentLauncher.launch(
                            arrayOf("application/pdf", "image/*", "application/json", "text/plain"),
                        )
                    },
                    enabled = unlocked && !busy,
                    modifier = Modifier.weight(1f),
                ) {
                    Text("PDF / JSON")
                }
            }
            OutlinedButton(
                onClick = { showPasteDialog = true },
                enabled = unlocked && !busy,
                modifier = Modifier.fillMaxWidth(),
            ) {
                Text("Paste / Test Lab Text")
            }
        }
    }

    Card(modifier = Modifier.fillMaxWidth()) {
        Column(
            modifier = Modifier.padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            Text(
                text = "Health Connect Weekly Sync (Read-Only)",
                style = MaterialTheme.typography.titleMedium,
                fontWeight = FontWeight.SemiBold,
            )
            val availabilityLabel = when (hcStatus.availability) {
                HealthConnectAvailability.AVAILABLE ->
                    "Available · ${hcStatus.grantedCount} / ${hcStatus.totalPermissions} read permissions granted"
                HealthConnectAvailability.PROVIDER_UPDATE_REQUIRED ->
                    "Provider update required"
                HealthConnectAvailability.UNAVAILABLE ->
                    "Unavailable on this Android device"
            }
            Text(availabilityLabel, style = MaterialTheme.typography.bodySmall)

            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                OutlinedButton(
                    onClick = { hcPermissionLauncher.launch(HealthConnectReader.READ_PERMISSIONS) },
                    enabled = unlocked && !busy && hcStatus.availability == HealthConnectAvailability.AVAILABLE,
                    modifier = Modifier.weight(1f),
                ) {
                    Text("Permissions")
                }
                Button(
                    onClick = {
                        scope.launch {
                            onSetBusy(true)
                            try {
                                val out = HealthConnectReader.readWeeklyWearables(context, weeks = 12)
                                val rawCount = out.sampleSet.totalRawSamples
                                if (rawCount == 0) {
                                    onStatusMessage(
                                        "Health Connect returned 0 records in last 12 weeks (${out.grantedPermissions.size} permissions active).",
                                    )
                                } else {
                                    onImportWearablesJson(
                                        out.bundleJson,
                                        "Health Connect ($rawCount raw records)",
                                    )
                                }
                            } catch (c: CancellationException) {
                                throw c
                            } catch (t: Throwable) {
                                onStatusMessage("Health Connect sync failed: ${t.message ?: t.javaClass.simpleName}")
                            } finally {
                                refreshHealthConnectStatus()
                                onSetBusy(false)
                            }
                        }
                    },
                    enabled = unlocked && !busy && hcStatus.availability == HealthConnectAvailability.AVAILABLE,
                    modifier = Modifier.weight(1.2f),
                ) {
                    Text("Sync 12 Weeks")
                }
            }

            TextButton(
                onClick = {
                    context.startActivity(
                        android.content.Intent(context, PrivacyRationaleActivity::class.java),
                    )
                },
            ) {
                Text("View Health Connect Privacy Rationale")
            }
        }
    }

    if (showPasteDialog) {
        PasteLabTextDialog(
            onDismiss = { showPasteDialog = false },
            onParseText = { text ->
                showPasteDialog = false
                val draft = LabReportOcrParser.parseText(
                    rawText = text,
                    documentTitle = "pasted-lab-text.txt",
                    engineLabel = "klarbefund-android (offline-parser)",
                )
                pendingDraft = draft
                onStatusMessage("Parsed ${draft.observations.size} lines offline; review before saving.")
            },
        )
    }

    pendingDraft?.let { draft ->
        OcrReviewDialog(
            initialDraft = draft,
            busy = busy,
            onDismiss = { pendingDraft = null },
            onConfirmSave = { reviewed ->
                pendingDraft = null
                scope.launch {
                    onSetBusy(true)
                    try {
                        val jsonBytes = LabReportOcrParser.toFhirBundleJson(
                            draft = reviewed,
                            patientId = "example-patient",
                            verifiedAtIso = Instant.now().toString(),
                        )
                        onImportReportJson(
                            jsonBytes,
                            "Verified OCR report ${reviewed.effectiveDate}",
                        )
                    } catch (c: CancellationException) {
                        throw c
                    } catch (t: Throwable) {
                        onStatusMessage("Failed to save reviewed report: ${t.message ?: t.javaClass.simpleName}")
                    } finally {
                        onSetBusy(false)
                    }
                }
            },
        )
    }
}
