package red.mabu.klarbefund

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Checkbox
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import red.mabu.klarbefund.ingest.AnalyteDictionary
import red.mabu.klarbefund.ingest.LabReportOcrParser
import red.mabu.klarbefund.ingest.OcrDraftObservation
import red.mabu.klarbefund.ingest.OcrDraftReport
import kotlin.math.roundToInt

/**
 * Editable patient-verification sheet before persisting on-device OCR readings
 * into the encrypted Relate graph. Edits preserve `epa-ingest-original-reading`
 * and record `epa-ingest-verified-by-patient`.
 */
@Composable
fun OcrReviewDialog(
    initialDraft: OcrDraftReport,
    busy: Boolean,
    onDismiss: () -> Unit,
    onConfirmSave: (OcrDraftReport) -> Unit,
) {
    var title by remember(initialDraft) { mutableStateOf(initialDraft.title) }
    var effectiveDate by remember(initialDraft) { mutableStateOf(initialDraft.effectiveDate) }
    var performer by remember(initialDraft) { mutableStateOf(initialDraft.performer.orEmpty()) }
    val rows = remember(initialDraft) {
        mutableStateListOf<OcrDraftObservation>().apply { addAll(initialDraft.observations) }
    }

    val validIncludedCount = rows.count { it.included && it.editedValueOrNull() != null && it.unit.isNotBlank() }
    val mappedCount = rows.count { it.included && it.isMapped }

    Dialog(
        onDismissRequest = { if (!busy) onDismiss() },
        properties = DialogProperties(usePlatformDefaultWidth = false),
    ) {
        Surface(
            modifier = Modifier
                .fillMaxWidth()
                .padding(12.dp),
            shape = MaterialTheme.shapes.large,
            tonalElevation = 4.dp,
        ) {
            Column(
                modifier = Modifier.padding(16.dp),
                verticalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                Text(
                    text = "Verify Scanned Lab Results",
                    style = MaterialTheme.typography.titleLarge,
                    fontWeight = FontWeight.SemiBold,
                )
                Text(
                    text = "Offline OCR extracted ${rows.size} candidate lines " +
                        "($validIncludedCount selected, $mappedCount LOINC-coded, " +
                        "${(initialDraft.averageConfidence * 100).roundToInt()}% avg confidence). " +
                        "Review or edit values before saving to your encrypted vault.",
                    style = MaterialTheme.typography.bodySmall,
                )

                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    OutlinedTextField(
                        value = effectiveDate,
                        onValueChange = { effectiveDate = it },
                        label = { Text("Report Date") },
                        singleLine = true,
                        modifier = Modifier.weight(1f),
                    )
                    OutlinedTextField(
                        value = performer,
                        onValueChange = { performer = it },
                        label = { Text("Lab / Practice") },
                        singleLine = true,
                        modifier = Modifier.weight(1.4f),
                    )
                }

                OutlinedTextField(
                    value = title,
                    onValueChange = { title = it },
                    label = { Text("Report Title") },
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth(),
                )

                HorizontalDivider()

                if (rows.isEmpty()) {
                    Text(
                        text = "No numeric lab rows detected. Try a sharper photo, PDF, or Paste Lab Text.",
                        style = MaterialTheme.typography.bodyMedium,
                        color = MaterialTheme.colorScheme.error,
                    )
                } else {
                    LazyColumn(
                        modifier = Modifier
                            .fillMaxWidth()
                            .heightIn(min = 120.dp, max = 360.dp),
                        verticalArrangement = Arrangement.spacedBy(10.dp),
                    ) {
                        itemsIndexed(rows, key = { _, item -> item.id }) { index, obs ->
                            Column(
                                modifier = Modifier.fillMaxWidth(),
                                verticalArrangement = Arrangement.spacedBy(6.dp),
                            ) {
                                Row(
                                    modifier = Modifier.fillMaxWidth(),
                                    verticalAlignment = Alignment.CenterVertically,
                                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                                ) {
                                    Checkbox(
                                        checked = obs.included,
                                        onCheckedChange = { checked ->
                                            rows[index] = obs.copy(included = checked)
                                        },
                                    )
                                    OutlinedTextField(
                                        value = obs.analyteName,
                                        onValueChange = { newName ->
                                            val match = AnalyteDictionary.match(newName, obs.unit)
                                            rows[index] = obs.copy(
                                                analyteName = newName,
                                                loincCode = match?.loincCode,
                                                loincDisplay = match?.loincDisplay,
                                            )
                                        },
                                        label = { Text("Analyte") },
                                        singleLine = true,
                                        modifier = Modifier.weight(1f),
                                    )
                                }

                                Row(
                                    modifier = Modifier.fillMaxWidth(),
                                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                                    verticalAlignment = Alignment.CenterVertically,
                                ) {
                                    OutlinedTextField(
                                        value = obs.comparator.orEmpty(),
                                        onValueChange = { cmp ->
                                            rows[index] = obs.copy(comparator = cmp.trim().takeIf { it.isNotEmpty() })
                                        },
                                        label = { Text("Cmp") },
                                        singleLine = true,
                                        modifier = Modifier.weight(0.45f),
                                    )
                                    OutlinedTextField(
                                        value = obs.valueText,
                                        onValueChange = { v ->
                                            rows[index] = obs.copy(valueText = v)
                                        },
                                        label = { Text("Value") },
                                        singleLine = true,
                                        isError = obs.included && obs.editedValueOrNull() == null,
                                        modifier = Modifier.weight(1f),
                                    )
                                    OutlinedTextField(
                                        value = obs.unit,
                                        onValueChange = { u ->
                                            // A known analyte follows the unit, even to "no code"
                                            // when the unit fits none: never keep the old unit's code.
                                            val match = AnalyteDictionary.match(obs.analyteName, u)
                                            rows[index] = obs.copy(
                                                unit = u,
                                                loincCode = if (match != null) match.loincCode else obs.loincCode,
                                                loincDisplay = if (match != null) match.loincDisplay else obs.loincDisplay,
                                            )
                                        },
                                        label = { Text("Unit") },
                                        singleLine = true,
                                        modifier = Modifier.weight(0.85f),
                                    )
                                }

                                val codingLabel = if (obs.isMapped) {
                                    "LOINC ${obs.loincCode}"
                                } else {
                                    "Unmapped (stored without fake LOINC)"
                                }
                                val refSuffix = obs.referenceText?.let { " | Ref: $it" }.orEmpty()
                                Text(
                                    text = "$codingLabel | ${(obs.confidence * 100).roundToInt()}%$refSuffix",
                                    style = MaterialTheme.typography.labelSmall,
                                    color = if (obs.isMapped) {
                                        MaterialTheme.colorScheme.primary
                                    } else {
                                        MaterialTheme.colorScheme.secondary
                                    },
                                )
                                Text(
                                    text = "OCR: ${obs.rawLine}",
                                    style = MaterialTheme.typography.labelSmall,
                                )
                                HorizontalDivider()
                            }
                        }
                    }
                }

                Spacer(modifier = Modifier.height(4.dp))
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    OutlinedButton(
                        onClick = onDismiss,
                        enabled = !busy,
                        modifier = Modifier.weight(1f),
                    ) {
                        Text("Cancel")
                    }
                    Button(
                        onClick = {
                            onConfirmSave(
                                initialDraft.copy(
                                    title = title.ifBlank { initialDraft.title },
                                    effectiveDate = effectiveDate.ifBlank { initialDraft.effectiveDate },
                                    performer = performer.trim().takeIf { it.isNotEmpty() },
                                    observations = rows.toList(),
                                ),
                            )
                        },
                        enabled = !busy && validIncludedCount > 0,
                        modifier = Modifier.weight(1.4f),
                    ) {
                        Text("Verify & Save ($validIncludedCount)")
                    }
                }
            }
        }
    }
}

@Composable
fun PasteLabTextDialog(
    onDismiss: () -> Unit,
    onParseText: (String) -> Unit,
) {
    var text by remember { mutableStateOf("") }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("Parse Lab Report Text (Offline)") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(
                    text = "Paste OCR or printout lines to review and code offline before saving.",
                    style = MaterialTheme.typography.bodySmall,
                )
                TextButton(
                    onClick = {
                        text = """
                            Gemeinschaftspraxis Musterstadt
                            Befunddatum: 04.09.2026
                            LDL-Cholesterin  141  mg/dl  < 116
                            HbA1c  5,4  %  4,0 - 6,0
                            NT-proBNP  1.240  pg/ml  < 125
                            Ferritin  <10  ug/l  30 - 400
                            CRP  0,31  mg/dl  Erw. unter 0,5
                            Akkermansia muciniphila  3,2  %
                        """.trimIndent()
                    },
                ) {
                    Text("Fill synthetic DE sample")
                }
                OutlinedTextField(
                    value = text,
                    onValueChange = { text = it },
                    label = { Text("Lab report lines") },
                    minLines = 6,
                    maxLines = 10,
                    modifier = Modifier.fillMaxWidth(),
                )
            }
        },
        confirmButton = {
            Button(
                onClick = { onParseText(text) },
                enabled = text.isNotBlank(),
            ) {
                Text("Review Lines")
            }
        },
        dismissButton = {
            OutlinedButton(onClick = onDismiss) {
                Text("Cancel")
            }
        },
    )
}
