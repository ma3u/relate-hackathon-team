package red.mabu.klarbefund.healthgraph

import java.security.MessageDigest
import java.util.Locale

data class ExportedReportBundle(
    val reportId: String,
    val contentHash: String,
    val jsonBytes: ByteArray,
)

data class ExportedWearablesBundle(
    val contentHash: String,
    val rowCount: Int,
    val jsonBytes: ByteArray,
)

/**
 * Reconstructs compliant FHIR R4 Bundles directly from the encrypted Relate health graph
 * so stored reports and wearable weekly means can be pushed over pinned HTTPS to Klarbefund
 * on Windows or Mac without retaining duplicate plaintext JSON files on disk.
 */
object FhirBundleExporter {
    private val REPORT_LIST_QUERY = """
        MATCH (p:Patient)-[:HAS_DIAGNOSTIC_REPORT]->(dr:DiagnosticReport)
        RETURN p.id AS patientId,
               p.birthYear AS birthYear,
               p.gender AS gender,
               dr.resourceId AS reportResourceId,
               dr.reportId AS reportId,
               dr.fhirId AS fhirId,
               dr.status AS status,
               dr.code AS code,
               dr.title AS title,
               dr.effectiveDate AS effectiveDate,
               dr.issued AS issued,
               dr.performer AS performer
        ORDER BY dr.effectiveDate, dr.reportId
    """.trimIndent()

    private val REPORT_DETAILS_QUERY = """
        MATCH (dr:DiagnosticReport {resourceId: ${'$'}reportResourceId})
        OPTIONAL MATCH (dr)-[:DERIVED_FROM]->(doc:DocumentReference)
        OPTIONAL MATCH (pv:Provenance)-[:TARGET]->(dr)
        RETURN doc.fhirId AS docFhirId,
               doc.title AS docTitle,
               doc.created AS docCreated,
               pv.recorded AS provRecorded,
               pv.activity AS provActivity,
               pv.agent AS provAgent
    """.trimIndent()

    private val REPORT_OBSERVATIONS_QUERY = """
        MATCH (dr:DiagnosticReport {resourceId: ${'$'}reportResourceId})-[:HAS_RESULT]->(o:Observation)
        RETURN o.resourceId AS resourceId,
               o.fhirId AS fhirId,
               o.code AS code,
               o.loincDisplay AS loincDisplay,
               o.display AS display,
               o.valueQuantity AS valueQuantity,
               o.comparator AS comparator,
               o.unit AS unit,
               o.ucum AS ucum,
               o.referenceLow AS referenceLow,
               o.referenceHigh AS referenceHigh,
               o.referenceText AS referenceText,
               o.effectiveDate AS effectiveDate,
               o.category AS category,
               o.status AS status,
               o.sourceKind AS sourceKind,
               o.sourceLine AS sourceLine,
               o.ocrConfidence AS ocrConfidence,
               o.verifiedByPatientAt AS verifiedByPatientAt,
               o.originalReading AS originalReading,
               o.unmappedReason AS unmappedReason,
               o.taxonCode AS taxonCode,
               o.taxonDisplay AS taxonDisplay,
               o.repeatedOnReport AS repeatedOnReport
        ORDER BY o.resourceId
    """.trimIndent()

    private val WEARABLES_QUERY = """
        MATCH (p:Patient)-[:HAS_OBSERVATION]->(o:Observation {sourceReport: ${'$'}source})
        RETURN p.id AS patientId,
               o.fhirId AS fhirId,
               o.code AS code,
               o.loincDisplay AS loincDisplay,
               o.display AS display,
               o.valueQuantity AS valueQuantity,
               o.unit AS unit,
               o.effectiveStart AS effectiveStart,
               o.effectiveDate AS effectiveDate,
               o.category AS category,
               o.performer AS performer,
               o.note AS note
        ORDER BY o.effectiveStart, o.code
    """.trimIndent()

    fun exportAllReports(store: HealthStore): List<ExportedReportBundle> {
        val reports = store.queryObjects(REPORT_LIST_QUERY)
        return reports.mapNotNull { row ->
            val patientId = row.getNonEmptyText("patientId") ?: return@mapNotNull null
            val reportResourceId = row.getNonEmptyText("reportResourceId") ?: return@mapNotNull null
            val reportId = row.getNonEmptyText("reportId") ?: reportResourceId

            val details = store.queryObjects(
                REPORT_DETAILS_QUERY,
                mapOf("reportResourceId" to reportResourceId),
            ).firstOrNull().orEmpty()

            val observations = store.queryObjects(
                REPORT_OBSERVATIONS_QUERY,
                mapOf("reportResourceId" to reportResourceId),
            )

            val entries = ArrayList<Map<String, Any?>>()
            entries.add(mapOf("resource" to buildPatientResource(patientId, row)))
            entries.add(mapOf("resource" to buildDiagnosticReportResource(row)))

            if (details.getNonEmptyText("docFhirId") != null || details.getNonEmptyText("docTitle") != null) {
                entries.add(mapOf("resource" to buildDocumentReferenceResource(details)))
            }
            if (details.getNonEmptyText("provRecorded") != null ||
                details.getNonEmptyText("provActivity") != null ||
                details.getNonEmptyText("provAgent") != null
            ) {
                entries.add(mapOf("resource" to buildProvenanceResource(details)))
            }

            for (obs in observations) {
                val repeats = ((obs["repeatedOnReport"] as? Number)?.toInt() ?: 1).coerceAtLeast(1)
                val obsResource = buildObservationResource(obs)
                repeat(repeats) {
                    entries.add(mapOf("resource" to obsResource))
                }
            }

            val bundle = linkedMapOf<String, Any?>(
                "resourceType" to "Bundle",
                "type" to "collection",
                "identifier" to mapOf("value" to reportId),
                "entry" to entries,
            )
            val jsonBytes = JsonHelpers.toJsonString(bundle).toByteArray(Charsets.UTF_8)
            ExportedReportBundle(
                reportId = reportId,
                contentHash = sha256Hex(jsonBytes),
                jsonBytes = jsonBytes,
            )
        }
    }

    fun exportWearables(store: HealthStore): ExportedWearablesBundle? {
        val rows = store.queryObjects(
            WEARABLES_QUERY,
            mapOf("source" to FhirParser.WEARABLE_SOURCE_REPORT),
        )
        if (rows.isEmpty()) return null

        val patientId = rows.first().getNonEmptyText("patientId") ?: store.singlePatient()
        val entries = ArrayList<Map<String, Any?>>(rows.size + 1)
        entries.add(mapOf("resource" to mapOf("resourceType" to "Patient", "id" to patientId)))

        for (row in rows) {
            val code = row.getNonEmptyText("code") ?: continue
            val value = row["valueQuantity"] ?: continue
            val unit = row.getNonEmptyText("unit") ?: continue
            val start = row.getNonEmptyText("effectiveStart") ?: continue
            val end = row.getNonEmptyText("effectiveDate") ?: continue
            val cat = row.getNonEmptyText("category") ?: "vital-signs"

            val obs = linkedMapOf<String, Any?>(
                "resourceType" to "Observation",
                "id" to (row.getNonEmptyText("fhirId") ?: "$code-${start.take(10)}"),
                "status" to "final",
                "category" to listOf(
                    mapOf(
                        "coding" to listOf(
                            mapOf("system" to FhirParser.OBSERVATION_CATEGORY, "code" to cat),
                        )
                    )
                ),
                "code" to linkedMapOf<String, Any?>(
                    "text" to (row.getNonEmptyText("display") ?: row.getNonEmptyText("loincDisplay") ?: code),
                    "coding" to listOf(
                        linkedMapOf<String, Any?>(
                            "system" to FhirParser.LOINC,
                            "code" to code,
                            "display" to (row.getNonEmptyText("loincDisplay") ?: row.getNonEmptyText("display") ?: code),
                        )
                    ),
                ),
                "effectivePeriod" to mapOf("start" to start, "end" to end),
                "valueQuantity" to mapOf(
                    "value" to value,
                    "system" to FhirParser.UCUM,
                    "code" to unit,
                    "unit" to unit,
                ),
            )
            row.getNonEmptyText("performer")?.let { obs["device"] = mapOf("display" to it) }
            row.getNonEmptyText("note")?.let { obs["note"] = listOf(mapOf("text" to it)) }
            entries.add(mapOf("resource" to obs))
        }

        if (entries.size <= 1) return null
        val bundle = linkedMapOf<String, Any?>(
            "resourceType" to "Bundle",
            "type" to "collection",
            "entry" to entries,
        )
        val jsonBytes = JsonHelpers.toJsonString(bundle).toByteArray(Charsets.UTF_8)
        return ExportedWearablesBundle(
            contentHash = sha256Hex(jsonBytes),
            rowCount = entries.size - 1,
            jsonBytes = jsonBytes,
        )
    }

    private fun buildPatientResource(patientId: String, row: Map<String, Any?>): Map<String, Any?> {
        val out = linkedMapOf<String, Any?>(
            "resourceType" to "Patient",
            "id" to patientId,
        )
        val year = (row["birthYear"] as? Number)?.toInt()
        if (year != null && year in 1900..2100) {
            out["birthDate"] = String.format(Locale.ROOT, "%04d-01-01", year)
        }
        row.getNonEmptyText("gender")?.let { out["gender"] = it }
        return out
    }

    private fun buildDiagnosticReportResource(row: Map<String, Any?>): Map<String, Any?> {
        val dr = linkedMapOf<String, Any?>(
            "resourceType" to "DiagnosticReport",
            "status" to (row.getNonEmptyText("status") ?: "final"),
        )
        row.getNonEmptyText("fhirId")?.let { dr["id"] = it }
        row.getNonEmptyText("effectiveDate")?.let { dr["effectiveDateTime"] = it }
        row.getNonEmptyText("issued")?.let { dr["issued"] = it }
        row.getNonEmptyText("performer")?.let { dr["performer"] = listOf(mapOf("display" to it)) }

        val codeObj = linkedMapOf<String, Any?>()
        row.getNonEmptyText("title")?.let { codeObj["text"] = it }
        row.getNonEmptyText("code")?.let { loinc ->
            codeObj["coding"] = listOf(mapOf("system" to FhirParser.LOINC, "code" to loinc))
        }
        if (codeObj.isNotEmpty()) {
            dr["code"] = codeObj
        }
        return dr
    }

    private fun buildDocumentReferenceResource(details: Map<String, Any?>): Map<String, Any?> {
        val doc = linkedMapOf<String, Any?>(
            "resourceType" to "DocumentReference",
        )
        details.getNonEmptyText("docFhirId")?.let { doc["id"] = it }
        val attachment = linkedMapOf<String, Any?>()
        details.getNonEmptyText("docTitle")?.let {
            doc["description"] = it
            attachment["title"] = it
        }
        details.getNonEmptyText("docCreated")?.let { attachment["creation"] = it }
        if (attachment.isNotEmpty()) {
            doc["content"] = listOf(mapOf("attachment" to attachment))
        }
        return doc
    }

    private fun buildProvenanceResource(details: Map<String, Any?>): Map<String, Any?> {
        val pv = linkedMapOf<String, Any?>(
            "resourceType" to "Provenance",
        )
        details.getNonEmptyText("provRecorded")?.let { pv["recorded"] = it }
        details.getNonEmptyText("provActivity")?.let { pv["activity"] = mapOf("text" to it) }
        details.getNonEmptyText("provAgent")?.let { pv["agent"] = listOf(mapOf("who" to mapOf("display" to it))) }
        return pv
    }

    private fun buildObservationResource(obs: Map<String, Any?>): Map<String, Any?> {
        val res = linkedMapOf<String, Any?>(
            "resourceType" to "Observation",
            "status" to (obs.getNonEmptyText("status") ?: "preliminary"),
        )
        obs.getNonEmptyText("fhirId")?.let { res["id"] = it }
        obs.getNonEmptyText("effectiveDate")?.let { res["effectiveDateTime"] = it }

        val category = obs.getNonEmptyText("category") ?: "laboratory"
        res["category"] = listOf(
            mapOf("coding" to listOf(mapOf("system" to FhirParser.OBSERVATION_CATEGORY, "code" to category)))
        )

        val codeObj = linkedMapOf<String, Any?>()
        obs.getNonEmptyText("display")?.let { codeObj["text"] = it }
        val loincCode = obs.getNonEmptyText("code")
        if (loincCode != null) {
            val coding = linkedMapOf<String, Any?>(
                "system" to FhirParser.LOINC,
                "code" to loincCode,
            )
            obs.getNonEmptyText("loincDisplay")?.let { coding["display"] = it }
            codeObj["coding"] = listOf(coding)
        } else {
            obs.getNonEmptyText("unmappedReason")?.let { reason ->
                codeObj["extension"] = listOf(
                    mapOf(
                        "url" to FhirParser.DATA_ABSENT,
                        "valueCode" to "unknown",
                        "_valueCode" to mapOf(
                            "extension" to listOf(
                                mapOf("url" to FhirParser.RENDERED, "valueString" to reason)
                            )
                        ),
                    )
                )
            }
        }
        res["code"] = codeObj

        val q = linkedMapOf<String, Any?>()
        obs["valueQuantity"]?.let { q["value"] = it }
        obs.getNonEmptyText("comparator")?.let { q["comparator"] = it }
        obs.getNonEmptyText("unit")?.let { unit ->
            q["unit"] = unit
            val isUcum = obs["ucum"] != false
            if (isUcum) {
                q["system"] = FhirParser.UCUM
                q["code"] = unit
            } else {
                q["system"] = "urn:oid:non-ucum"
            }
        }
        if (q.isNotEmpty()) {
            res["valueQuantity"] = q
        }

        val refRange = linkedMapOf<String, Any?>()
        obs["referenceLow"]?.let { refRange["low"] = mapOf("value" to it) }
        obs["referenceHigh"]?.let { refRange["high"] = mapOf("value" to it) }
        obs.getNonEmptyText("referenceText")?.let { refRange["text"] = it }
        if (refRange.isNotEmpty()) {
            res["referenceRange"] = listOf(refRange)
        }

        obs.getNonEmptyText("taxonCode")?.let { tc ->
            val tcObj = linkedMapOf<String, Any?>(
                "system" to FhirParser.NCBI_TAXON,
                "code" to tc,
            )
            obs.getNonEmptyText("taxonDisplay")?.let { tcObj["display"] = it }
            res["component"] = listOf(
                mapOf("valueCodeableConcept" to mapOf("coding" to listOf(tcObj)))
            )
        }

        val exts = ArrayList<Map<String, Any?>>()
        fun addExt(name: String, key: String, valKey: String) {
            val v = obs[key] ?: return
            exts.add(mapOf("url" to FhirParser.EXT_PREFIX + name, valKey to v))
        }
        addExt("source-kind", "sourceKind", "valueCode")
        addExt("source-line", "sourceLine", "valueString")
        addExt("ocr-confidence", "ocrConfidence", "valueDecimal")
        addExt("verified-by-patient", "verifiedByPatientAt", "valueDateTime")
        addExt("original-reading", "originalReading", "valueString")
        if (exts.isNotEmpty()) {
            res["extension"] = exts
        }

        return res
    }

    private fun sha256Hex(bytes: ByteArray): String {
        val digest = MessageDigest.getInstance("SHA-256").digest(bytes)
        return digest.joinToString("") { String.format(Locale.ROOT, "%02x", it) }
    }
}
