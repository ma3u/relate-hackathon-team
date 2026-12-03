package red.mabu.klarbefund.ingest

import red.mabu.klarbefund.healthgraph.FhirParser
import red.mabu.klarbefund.healthgraph.JsonHelpers
import java.security.MessageDigest
import java.time.Instant
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.time.format.DateTimeParseException
import java.util.Locale

data class OcrTextLine(
    val text: String,
    val confidence: Double = 0.90,
    val sourceRegion: String? = null,
)

data class OcrDraftObservation(
    val id: String,
    val rawLine: String,
    val analyteName: String,
    val comparator: String?,
    val valueText: String,
    val unit: String,
    val referenceText: String?,
    val loincCode: String?,
    val loincDisplay: String?,
    val confidence: Double,
    val sourceRegion: String?,
    val originalReading: String,
    val included: Boolean = true,
) {
    fun editedValueOrNull(): Double? = LabReportOcrParser.parseLocalizedNumber(valueText)

    val isMapped: Boolean
        get() = !loincCode.isNullOrBlank()
}

data class OcrDraftReport(
    val reportId: String,
    val title: String,
    val effectiveDate: String,
    val performer: String?,
    val rawText: String,
    val documentTitle: String?,
    val observations: List<OcrDraftObservation>,
    val engineLabel: String = DEFAULT_ENGINE_LABEL,
) {
    val averageConfidence: Double
        get() = if (observations.isEmpty()) 0.0 else observations.map { it.confidence }.average()

    companion object {
        const val DEFAULT_ENGINE_LABEL = "klarbefund-android (mlkit-text-recognition)"
    }
}

/**
 * Pure-Kotlin offline parser for scanned/pasted lab report lines (DE + EN)
 * and FHIR R4 `"collection"` Bundle serializer compatible with [FhirParser].
 */
object LabReportOcrParser {
    private val isoDateRegex = Regex("""\b(20\d{2}-\d{2}-\d{2})\b""")
    private val germanDateRegex = Regex("""\b(\d{1,2})\.(\d{1,2})\.(20\d{2})\b""")
    private val linePattern = Regex(
        """^(.+?)\s{1,}(?:(<=|>=|≤|≥|<|>)\s*)?(\d+(?:[.,]\d+)?(?:\.\d{3})?(?:,\d+)?)\s*(?:\(([HLhl+-])\)|([HL*↑↓]))?\s+([%a-zA-Zµμ/^*{}0-9.\[\]-]+(?:/[a-zA-Zµμ0-9.{}_²2-]+)*)(?:\s+(?:\(([HLhl+-])\)|([HL*↑↓])))?(?:\s+(.*))?$""",
    )
    private val noisePrefixes = listOf(
        "datum", "befunddatum", "eingang", "eingangsdatum", "ausgang", "entnahme",
        "patient", "name", "vorname", "geb", "geburtsdatum", "seite ", "page ",
        "tel", "fax", "iban", "bic", "ust-id", "steuer", "befundbericht",
        "laborbericht", "lab report", "untersuchung", "parameter", "ergebnis",
        "einheit", "referenz", "normbereich", "reference", "analyte", "result",
    )

    fun parseText(
        rawText: String,
        documentTitle: String? = null,
        engineLabel: String = OcrDraftReport.DEFAULT_ENGINE_LABEL,
        fallbackDate: String = LocalDate.now().toString(),
    ): OcrDraftReport {
        val lines = rawText.replace("\r\n", "\n")
            .split('\n')
            .mapNotNull { line -> line.trim().takeIf { it.isNotEmpty() } }
            .map { OcrTextLine(text = it, confidence = 0.90, sourceRegion = null) }
        return parseLines(
            lines = lines,
            documentTitle = documentTitle,
            engineLabel = engineLabel,
            fallbackDate = fallbackDate,
        )
    }

    fun parseLines(
        lines: List<OcrTextLine>,
        documentTitle: String? = null,
        engineLabel: String = OcrDraftReport.DEFAULT_ENGINE_LABEL,
        fallbackDate: String = LocalDate.now().toString(),
    ): OcrDraftReport {
        val rawJoined = lines.joinToString("\n") { it.text }
        val effectiveDate = extractDate(rawJoined) ?: fallbackDate
        val performer = extractPerformer(lines)
        val observations = ArrayList<OcrDraftObservation>()

        for (line in lines) {
            val parsed = parseObservationLine(line, index = observations.size + 1)
            if (parsed != null) {
                observations.add(parsed)
            }
        }

        val basis = "$effectiveDate|${performer.orEmpty()}|${documentTitle.orEmpty()}|$rawJoined"
        val reportId = "rpt-" + sha256Hex(basis).take(12)
        val title = performer?.let { "Laborbefund ($it)" }
            ?: documentTitle?.takeIf { it.isNotBlank() }
            ?: "Scanned lab report"

        return OcrDraftReport(
            reportId = reportId,
            title = title,
            effectiveDate = effectiveDate,
            performer = performer,
            rawText = rawJoined,
            documentTitle = documentTitle,
            observations = observations,
            engineLabel = engineLabel,
        )
    }

    fun parseObservationLine(line: OcrTextLine, index: Int): OcrDraftObservation? {
        val normalizedSpace = line.text.trim().replace('\t', ' ').replace(Regex("\\s{2,}"), "  ")
        if (normalizedSpace.length < 4) return null
        val lower = normalizedSpace.lowercase(Locale.ROOT)
        if (noisePrefixes.any { lower.startsWith(it) && !lower.contains("  ") }) {
            return null
        }

        // Prefer splitting on 2+ spaces first (typical column-aligned PDF/OCR lines), else regex fallback.
        val parsed = parseColumnarLine(normalizedSpace) ?: parseSingleSpaceFallback(normalizedSpace) ?: return null
        val analyteName = parsed.analyteName.trim().trimEnd(':', ';')
        if (analyteName.length < 2 || analyteName.all { !it.isLetter() }) return null
        if (noisePrefixes.any { analyteName.lowercase(Locale.ROOT).startsWith(it) }) return null

        val numericValue = parseLocalizedNumber(parsed.rawNumber) ?: return null
        val canonicalUnit = AnalyteDictionary.canonicalizeUnit(parsed.rawUnit)
        if (canonicalUnit.isEmpty() || !looksLikeUnit(canonicalUnit)) return null

        val match = AnalyteDictionary.match(analyteName, canonicalUnit)
        val formattedNumber = formatCompactNumber(numericValue)
        val comparator = normalizeComparator(parsed.comparator)
        val refText = cleanReferenceText(parsed.referenceText)
        val originalReading = buildString {
            if (comparator != null) append(comparator)
            append(formattedNumber)
            append(' ')
            append(canonicalUnit)
        }

        return OcrDraftObservation(
            id = "obs-$index",
            rawLine = line.text.trim(),
            analyteName = analyteName,
            comparator = comparator,
            valueText = formattedNumber,
            unit = canonicalUnit,
            referenceText = refText,
            loincCode = match?.loincCode,
            loincDisplay = match?.loincDisplay,
            confidence = line.confidence.coerceIn(0.0, 1.0),
            sourceRegion = line.sourceRegion,
            originalReading = originalReading,
            included = true,
        )
    }

    fun toFhirBundleJson(
        draft: OcrDraftReport,
        patientId: String = "example-patient",
        verifiedAtIso: String? = Instant.now().toString(),
    ): ByteArray {
        val includedObs = draft.observations.filter { it.included && it.editedValueOrNull() != null && it.unit.isNotBlank() }
        require(includedObs.isNotEmpty()) { "At least one verified numeric observation is required." }

        val entries = ArrayList<Map<String, Any?>>()
        val obsTargetRefs = ArrayList<Map<String, Any?>>()
        val reportResultRefs = ArrayList<Map<String, Any?>>()

        entries.add(
            mapOf(
                "fullUrl" to "urn:uuid:Patient-$patientId",
                "resource" to mapOf(
                    "resourceType" to "Patient",
                    "id" to patientId,
                ),
            ),
        )

        val performerList = draft.performer?.takeIf { it.isNotBlank() }?.let {
            listOf(mapOf("display" to it))
        }

        val docTitle = draft.documentTitle?.takeIf { it.isNotBlank() }
        if (docTitle != null) {
            entries.add(
                mapOf(
                    "fullUrl" to "urn:uuid:DocumentReference-source-document",
                    "resource" to mapOf(
                        "resourceType" to "DocumentReference",
                        "id" to "source-document",
                        "status" to "current",
                        "description" to docTitle,
                        "subject" to mapOf("reference" to "Patient/$patientId"),
                        "content" to listOf(
                            mapOf(
                                "attachment" to mapOf(
                                    "contentType" to "application/pdf",
                                    "title" to docTitle,
                                    "creation" to (verifiedAtIso ?: "${draft.effectiveDate}T12:00:00Z"),
                                ),
                            ),
                        ),
                    ),
                ),
            )
        }

        for ((idx, item) in includedObs.withIndex()) {
            val obsId = "obs-${idx + 1}"
            val numVal = item.editedValueOrNull()!!
            val canonicalUnit = AnalyteDictionary.canonicalizeUnit(item.unit).ifEmpty { item.unit.trim() }
            val reMatched = if (item.loincCode.isNullOrBlank()) {
                AnalyteDictionary.match(item.analyteName, canonicalUnit)
            } else {
                null
            }
            val loincCode = item.loincCode?.takeIf { it.isNotBlank() } ?: reMatched?.loincCode
            val loincDisplay = item.loincDisplay?.takeIf { it.isNotBlank() } ?: reMatched?.loincDisplay

            val extensions = ArrayList<Map<String, Any?>>(6)
            extensions.add(
                mapOf(
                    "url" to "${FhirParser.EXT_PREFIX}source-kind",
                    "valueCode" to "ocr-transcribed",
                ),
            )
            extensions.add(
                mapOf(
                    "url" to "${FhirParser.EXT_PREFIX}source-line",
                    "valueString" to item.rawLine,
                ),
            )
            extensions.add(
                mapOf(
                    "url" to "${FhirParser.EXT_PREFIX}ocr-confidence",
                    "valueDecimal" to ((item.confidence * 100.0).toInt() / 100.0),
                ),
            )
            if (!item.sourceRegion.isNullOrBlank()) {
                extensions.add(
                    mapOf(
                        "url" to "${FhirParser.EXT_PREFIX}source-region",
                        "valueString" to item.sourceRegion,
                    ),
                )
            }
            if (!verifiedAtIso.isNullOrBlank()) {
                extensions.add(
                    mapOf(
                        "url" to "${FhirParser.EXT_PREFIX}verified-by-patient",
                        "valueDateTime" to verifiedAtIso,
                    ),
                )
            }
            val currentReading = buildString {
                if (!item.comparator.isNullOrBlank()) append(item.comparator)
                append(formatCompactNumber(numVal))
                append(' ')
                append(canonicalUnit)
            }
            if (currentReading != item.originalReading) {
                extensions.add(
                    mapOf(
                        "url" to "${FhirParser.EXT_PREFIX}original-reading",
                        "valueString" to item.originalReading,
                    ),
                )
            }

            val codeConcept: Map<String, Any?> = if (loincCode != null) {
                mapOf(
                    "coding" to listOf(
                        mapOf(
                            "system" to FhirParser.LOINC,
                            "code" to loincCode,
                            "display" to (loincDisplay ?: item.analyteName),
                        ),
                    ),
                    "text" to item.analyteName,
                )
            } else {
                mapOf(
                    "extension" to listOf(
                        mapOf(
                            "url" to FhirParser.DATA_ABSENT,
                            "valueCode" to "not-applicable",
                            "_valueCode" to mapOf(
                                "extension" to listOf(
                                    mapOf(
                                        "url" to FhirParser.RENDERED,
                                        "valueString" to "Not coded: not in the analyte dictionary",
                                    ),
                                ),
                            ),
                        ),
                    ),
                    "text" to item.analyteName,
                )
            }

            val valueQuantity = LinkedHashMap<String, Any?>().apply {
                put("value", numVal)
                if (!item.comparator.isNullOrBlank()) {
                    put("comparator", item.comparator)
                }
                put("unit", canonicalUnit)
                put("system", FhirParser.UCUM)
                put("code", canonicalUnit)
            }

            val categoryCode = if (loincCode == "29463-7" || loincCode == "39156-5" || loincCode == "8280-0") {
                "vital-signs" to "Vital Signs"
            } else {
                "laboratory" to "Laboratory"
            }

            val obsResource = LinkedHashMap<String, Any?>().apply {
                put("resourceType", "Observation")
                put("id", obsId)
                put("status", "preliminary")
                put("extension", extensions)
                put(
                    "category",
                    listOf(
                        mapOf(
                            "coding" to listOf(
                                mapOf(
                                    "system" to FhirParser.OBSERVATION_CATEGORY,
                                    "code" to categoryCode.first,
                                    "display" to categoryCode.second,
                                ),
                            ),
                        ),
                    ),
                )
                put("code", codeConcept)
                put("subject", mapOf("reference" to "Patient/$patientId"))
                put("effectiveDateTime", draft.effectiveDate)
                put("valueQuantity", valueQuantity)
                parseReferenceRange(item.referenceText, canonicalUnit)?.let { rangeMap ->
                    put("referenceRange", listOf(rangeMap))
                }
            }

            entries.add(
                mapOf(
                    "fullUrl" to "urn:uuid:Observation-$obsId",
                    "resource" to obsResource,
                ),
            )
            obsTargetRefs.add(mapOf("reference" to "Observation/$obsId"))
            reportResultRefs.add(mapOf("reference" to "Observation/$obsId"))
        }

        val drResource = LinkedHashMap<String, Any?>().apply {
            put("resourceType", "DiagnosticReport")
            put("id", "report-1")
            put("status", "preliminary")
            put("code", mapOf("text" to draft.title))
            put("subject", mapOf("reference" to "Patient/$patientId"))
            put("effectiveDateTime", draft.effectiveDate)
            put("issued", verifiedAtIso ?: "${draft.effectiveDate}T12:00:00Z")
            if (performerList != null) {
                put("performer", performerList)
            }
            put("result", reportResultRefs)
        }
        entries.add(1, mapOf("fullUrl" to "urn:uuid:DiagnosticReport-report-1", "resource" to drResource))

        val provenanceTargets = ArrayList<Map<String, Any?>>().apply {
            add(mapOf("reference" to "DiagnosticReport/report-1"))
            addAll(obsTargetRefs)
        }
        val provenanceResource = LinkedHashMap<String, Any?>().apply {
            put("resourceType", "Provenance")
            put("id", "provenance-1")
            put("target", provenanceTargets)
            put("recorded", verifiedAtIso ?: "${draft.effectiveDate}T12:00:00Z")
            put(
                "activity",
                mapOf(
                    "coding" to listOf(
                        mapOf(
                            "system" to "http://terminology.hl7.org/CodeSystem/v3-DataOperation",
                            "code" to "DERIVE",
                            "display" to "derive",
                        ),
                    ),
                    "text" to "Values transcribed from a scanned document by OCR",
                ),
            )
            put(
                "agent",
                listOf(
                    mapOf(
                        "type" to mapOf(
                            "coding" to listOf(
                                mapOf(
                                    "system" to "http://terminology.hl7.org/CodeSystem/provenance-participant-type",
                                    "code" to "assembler",
                                ),
                            ),
                        ),
                        "who" to mapOf("display" to draft.engineLabel),
                    ),
                ),
            )
            if (docTitle != null) {
                put(
                    "entity",
                    listOf(
                        mapOf(
                            "role" to "source",
                            "what" to mapOf("reference" to "DocumentReference/source-document"),
                        ),
                    ),
                )
            }
        }
        entries.add(mapOf("fullUrl" to "urn:uuid:Provenance-provenance-1", "resource" to provenanceResource))

        val bundle = linkedMapOf<String, Any?>(
            "resourceType" to "Bundle",
            "type" to "collection",
            "identifier" to mapOf(
                "system" to "urn:klarbefund:report",
                "value" to draft.reportId,
            ),
            "entry" to entries,
        )
        return JsonHelpers.toJsonString(bundle).toByteArray(Charsets.UTF_8)
    }

    internal fun parseLocalizedNumber(raw: String): Double? {
        var s = raw.trim()
        if (s.isEmpty()) return null
        // German reports use a dot as the thousands separator (1.240 pg/ml -> 1240), so "d.ddd" stays
        // thousands: reading it as a decimal would turn a high value into a normal-looking one. Only a
        // leading 0 group can never be thousands (0.850 -> 0.85). With a comma decimal, 1.240,5 -> 1240.5.
        s = when {
            Regex("""^[1-9]\d{0,2}(?:\.\d{3})+,\d+$""").matches(s) ->
                s.replace(".", "").replace(',', '.')
            Regex("""^[1-9]\d{0,2}(?:\.\d{3})+$""").matches(s) ->
                s.replace(".", "")
            Regex("""^\d{1,3}(?:,\d{3})+\.\d+$""").matches(s) ->
                s.replace(",", "")
            s.contains(',') && !s.contains('.') ->
                s.replace(',', '.')
            else -> s
        }
        return s.toDoubleOrNull()?.takeIf { it.isFinite() }
    }

    private fun parseReferenceRange(refText: String?, unit: String): Map<String, Any?>? {
        val text = refText?.trim()?.takeIf { it.isNotEmpty() } ?: return null
        val range = LinkedHashMap<String, Any?>()
        val between = Regex("""(\d+(?:[.,]\d+)?(?:\.\d{3})?)\s*[-–bis]+\s*(\d+(?:[.,]\d+)?(?:\.\d{3})?)""").find(text)
        if (between != null) {
            val lo = parseLocalizedNumber(between.groupValues[1])
            val hi = parseLocalizedNumber(between.groupValues[2])
            if (lo != null) {
                range["low"] = mapOf("value" to lo, "unit" to unit, "system" to FhirParser.UCUM, "code" to unit)
            }
            if (hi != null) {
                range["high"] = mapOf("value" to hi, "unit" to unit, "system" to FhirParser.UCUM, "code" to unit)
            }
        } else {
            val upper = Regex("""(?:<=|<|≤|unter|bis|max\.?)\s*(\d+(?:[.,]\d+)?(?:\.\d{3})?)""", RegexOption.IGNORE_CASE).find(text)
            val lower = Regex("""(?:>=|>|≥|über|ab|min\.?)\s*(\d+(?:[.,]\d+)?(?:\.\d{3})?)""", RegexOption.IGNORE_CASE).find(text)
            if (upper != null) {
                parseLocalizedNumber(upper.groupValues[1])?.let { hi ->
                    range["high"] = mapOf("value" to hi, "unit" to unit, "system" to FhirParser.UCUM, "code" to unit)
                }
            } else if (lower != null) {
                parseLocalizedNumber(lower.groupValues[1])?.let { lo ->
                    range["low"] = mapOf("value" to lo, "unit" to unit, "system" to FhirParser.UCUM, "code" to unit)
                }
            }
        }
        range["text"] = text
        return range
    }

    private data class RawLineParts(
        val analyteName: String,
        val comparator: String?,
        val rawNumber: String,
        val rawUnit: String,
        val referenceText: String?,
    )

    private fun parseColumnarLine(line: String): RawLineParts? {
        val cols = line.split(Regex("""\s{2,}""")).map { it.trim() }.filter { it.isNotEmpty() }
        if (cols.size >= 3) {
            // Check col[1] for comparator + number and col[2] for unit
            val valToken = cols[1]
            val valMatch = Regex("""^(<=|>=|≤|≥|<|>)?\s*(\d+(?:[.,]\d+)?(?:\.\d{3})?(?:,\d+)?)(?:\s*(?:\([HLhl+-]\)|[HL*↑↓]))?$""")
                .matchEntire(valToken)
            if (valMatch != null) {
                val unitAndRef = cols.drop(2).joinToString("  ")
                val unitToken = unitAndRef.split(Regex("""\s+"""), limit = 2)
                return RawLineParts(
                    analyteName = cols[0],
                    comparator = valMatch.groupValues[1].takeIf { it.isNotEmpty() },
                    rawNumber = valMatch.groupValues[2],
                    rawUnit = unitToken[0],
                    referenceText = unitToken.getOrNull(1),
                )
            }
        }
        return null
    }

    private fun parseSingleSpaceFallback(line: String): RawLineParts? {
        val m = linePattern.matchEntire(line) ?: return null
        return RawLineParts(
            analyteName = m.groupValues[1],
            comparator = m.groupValues[2].takeIf { it.isNotEmpty() },
            rawNumber = m.groupValues[3],
            rawUnit = m.groupValues[6],
            referenceText = m.groupValues[9].takeIf { it.isNotEmpty() },
        )
    }

    private fun looksLikeUnit(unit: String): Boolean {
        if (unit == "%") return true
        if (unit.contains('/')) return true
        return unit.lowercase(Locale.ROOT) in setOf(
            "fl", "pg", "kg", "cm", "iu", "ms", "min", "bpm",
        )
    }

    private fun normalizeComparator(raw: String?): String? = when (raw?.trim()) {
        "<", "<=", ">", ">=" -> raw.trim()
        "≤" -> "<="
        "≥" -> ">="
        else -> null
    }

    private fun cleanReferenceText(raw: String?): String? {
        val trimmed = raw?.trim().orEmpty()
        return trimmed.takeIf { it.isNotEmpty() }
    }

    private fun formatCompactNumber(value: Double): String {
        val asLong = value.toLong()
        return if (asLong.toDouble() == value) asLong.toString() else value.toString()
    }

    private fun extractDate(rawText: String): String? {
        isoDateRegex.find(rawText)?.let { m ->
            val candidate = m.groupValues[1]
            if (isValidIsoDate(candidate)) return candidate
        }
        germanDateRegex.find(rawText)?.let { m ->
            val day = m.groupValues[1].toIntOrNull() ?: return@let
            val month = m.groupValues[2].toIntOrNull() ?: return@let
            val year = m.groupValues[3].toIntOrNull() ?: return@let
            try {
                return LocalDate.of(year, month, day).format(DateTimeFormatter.ISO_LOCAL_DATE)
            } catch (_: Exception) {
            }
        }
        return null
    }

    private fun isValidIsoDate(text: String): Boolean = try {
        LocalDate.parse(text, DateTimeFormatter.ISO_LOCAL_DATE)
        true
    } catch (_: DateTimeParseException) {
        false
    }

    private fun extractPerformer(lines: List<OcrTextLine>): String? {
        val prefixRegex = Regex("""^(Praxis|Labor|Lab|MVZ|Gemeinschaftspraxis|Universitätsklinikum|Klinikum|Zentrum)\b.+""", RegexOption.IGNORE_CASE)
        return lines.asSequence()
            .take(8)
            .map { it.text.trim() }
            .firstOrNull { line -> prefixRegex.matches(line) && line.length <= 96 }
    }

    private fun sha256Hex(text: String): String {
        val digest = MessageDigest.getInstance("SHA-256").digest(text.toByteArray(Charsets.UTF_8))
        return digest.joinToString("") { "%02x".format(it) }
    }
}
