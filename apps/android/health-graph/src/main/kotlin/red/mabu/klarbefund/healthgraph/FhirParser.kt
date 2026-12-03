package red.mabu.klarbefund.healthgraph

import java.security.MessageDigest
import java.util.Locale

data class SkippedItem(val id: String?, val reason: String) {
    fun toJson(): Map<String, Any?> = linkedMapOf(
        "id" to id,
        "reason" to reason,
    )
}

data class ParsedReport(
    val patientId: String,
    val reportId: String,
    val report: MutableMap<String, Any?>,
    val document: MutableMap<String, Any?>?,
    val provenance: MutableMap<String, Any?>?,
    val observations: MutableList<MutableMap<String, Any?>>,
    val patient: MutableMap<String, Any?>,
) {
    val unmapped: List<SkippedItem>
        get() = observations
            .filter { it["code"] == null }
            .map {
                SkippedItem(
                    id = it.getStringValue("fhirId"),
                    reason = it.getStringValue("unmappedReason") ?: "no LOINC code",
                )
            }

    val hubReady: Int
        get() = observations.count { it["hubEligible"] == true }
}

data class WearableMetricSpec(
    val unit: String,
    val min: Double,
    val max: Double,
)

object FhirParser {
    const val LOINC = "http://loinc.org"
    const val UCUM = "http://unitsofmeasure.org"
    const val NCBI_TAXON = "http://www.ncbi.nlm.nih.gov/taxonomy"
    const val EXT_PREFIX = "https://ehds.mabu.red/fhir/StructureDefinition/epa-ingest-"
    const val DATA_ABSENT = "http://hl7.org/fhir/StructureDefinition/data-absent-reason"
    const val RENDERED = "http://hl7.org/fhir/StructureDefinition/rendered-value"
    const val OBSERVATION_CATEGORY = "http://terminology.hl7.org/CodeSystem/observation-category"

    const val WEARABLE_SOURCE_REPORT = "apple-health-weekly"
    const val WEARABLE_SOURCE_KIND = "device-weekly-mean"

    val WEARABLE_METRICS: Map<String, WearableMetricSpec> = linkedMapOf(
        "40443-4" to WearableMetricSpec("/min", 20.0, 250.0),
        "80404-7" to WearableMetricSpec("ms", 1.0, 500.0),
        "41950-7" to WearableMetricSpec("/d", 0.0, 200_000.0),
        "29463-7" to WearableMetricSpec("kg", 2.0, 500.0),
        "55411-3" to WearableMetricSpec("min/d", 0.0, 1440.0),
        "94122-9" to WearableMetricSpec("mL/min/kg", 5.0, 95.0),
        "9279-1" to WearableMetricSpec("/min", 3.0, 70.0),
        "59408-5" to WearableMetricSpec("%", 50.0, 100.0),
        "41981-2" to WearableMetricSpec("kcal/d", 0.0, 15_000.0),
        "41982-0" to WearableMetricSpec("%", 1.0, 75.0),
        "93832-4" to WearableMetricSpec("h/d", 0.0, 24.0),
        "93831-6" to WearableMetricSpec("min/d", 0.0, 1440.0),
        "93829-0" to WearableMetricSpec("min/d", 0.0, 1440.0),
        "93830-8" to WearableMetricSpec("min/d", 0.0, 1440.0),
    )

    private val VALID_GENDERS = setOf("male", "female", "other", "unknown")

    fun loadBundle(data: ByteArray): MutableMap<String, Any?> {
        val top = JsonHelpers.parseObject(data)
        val bundle = top.getObject("bundle") ?: top
        if (bundle.getStringValue("resourceType") != "Bundle") {
            throw HealthGraphException("not a FHIR Bundle")
        }
        return bundle
    }

    private fun extValue(resource: Map<String, Any?>, name: String): Any? {
        for (ext in resource.getObjects("extension")) {
            if (ext.getStringValue("url") != EXT_PREFIX + name) continue
            val key = ext.keys.filter { it.startsWith("value") }.minOrNull()
            if (key != null) return ext[key]
        }
        return null
    }

    private fun coding(concept: Map<String, Any?>?, system: String): MutableMap<String, Any?>? {
        if (concept == null) return null
        return concept.getObjects("coding").firstOrNull {
            it.getStringValue("system") == system && it.getNonEmptyText("code") != null
        }
    }

    private fun unmappedReason(code: Map<String, Any?>): String? {
        for (ext in code.getObjects("extension")) {
            if (ext.getStringValue("url") != DATA_ABSENT) continue
            val nested = ext.getObject("_valueCode")
            if (nested != null) {
                for (r in nested.getObjects("extension")) {
                    if (r.getStringValue("url") == RENDERED) {
                        val s = r.getStringValue("valueString")
                        if (s != null) return s
                    }
                }
            }
            return ext.getStringValue("valueCode")
        }
        return null
    }

    private fun computeReportId(bundle: Map<String, Any?>, report: Map<String, Any?>): String {
        val id = bundle.getObject("identifier")?.getNonEmptyText("value")
        if (id != null) return id

        val basis = JsonHelpers.pythonDumps(
            listOf(
                report["effectiveDateTime"],
                report["presentedForm"],
                report["performer"],
            )
        )
        val digest = MessageDigest.getInstance("SHA-256").digest(basis.toByteArray(Charsets.UTF_8))
        val hex = digest.joinToString("") { String.format(Locale.ROOT, "%02x", it) }
        return "rpt-" + hex.substring(0, 12)
    }

    fun parseBundle(bundle: Map<String, Any?>, reportId: String? = null): ParsedReport {
        val byType = HashMap<String, MutableList<MutableMap<String, Any?>>>()
        for (entry in bundle.getObjects("entry")) {
            val res = entry.getObject("resource") ?: continue
            val rt = res.getStringValue("resourceType") ?: continue
            byType.getOrPut(rt) { ArrayList() }.add(res)
        }

        val patients = byType["Patient"]
        if (patients == null || patients.size != 1) {
            throw HealthGraphException("expected exactly one Patient in the bundle")
        }
        val patientId = patients[0].getStringValue("id")
            ?: throw HealthGraphException("expected exactly one Patient in the bundle")

        val dr = byType["DiagnosticReport"]?.firstOrNull() ?: LinkedHashMap()
        val rid = if (!reportId.isNullOrEmpty()) reportId else computeReportId(bundle, dr)
        val prefix = "$patientId-$rid"
        val patient = patientAttributes(patients[0])
        val performer = dr.getObjects("performer")
            .mapNotNull { it.getNonEmptyText("display") }
            .firstOrNull()

        val drCode = dr.getObject("code")
        val report = linkedMapOf<String, Any?>(
            "resourceId" to prefix,
            "reportId" to rid,
            "fhirId" to dr["id"],
            "status" to dr["status"],
            "code" to coding(drCode, LOINC)?.get("code"),
            "title" to drCode?.get("text"),
            "effectiveDate" to dr["effectiveDateTime"],
            "issued" to dr["issued"],
            "performer" to performer,
        )

        val docs = byType["DocumentReference"]
        val document = if (!docs.isNullOrEmpty()) {
            val doc = docs[0]
            val att = doc.getObjects("content").firstOrNull()?.getObject("attachment") ?: emptyMap()
            linkedMapOf<String, Any?>(
                "resourceId" to "$prefix-doc",
                "fhirId" to doc["id"],
                "title" to (att.getNonEmptyText("title") ?: doc.getStringValue("description")),
                "created" to att["creation"],
            )
        } else {
            null
        }

        val provs = byType["Provenance"]
        val provenance = if (!provs.isNullOrEmpty()) {
            val prov = provs[0]
            linkedMapOf<String, Any?>(
                "resourceId" to "$prefix-prov",
                "recorded" to prov["recorded"],
                "activity" to prov.getObject("activity")?.get("text"),
                "agent" to prov.getObjects("agent").firstOrNull()?.getObject("who")?.get("display"),
            )
        } else {
            null
        }

        val observations = ArrayList<MutableMap<String, Any?>>()
        val rawObs = byType["Observation"].orEmpty()
        rawObs.forEachIndexed { offset, o ->
            val code = o.getObject("code") ?: emptyMap()
            val lc = coding(code, LOINC)
            val q = o.getObject("valueQuantity") ?: emptyMap()
            val range = o.getObjects("referenceRange").firstOrNull() ?: emptyMap()
            val category = coding(o.getObjects("category").firstOrNull(), OBSERVATION_CATEGORY)

            var taxon: Map<String, Any?>? = null
            for (comp in o.getObjects("component")) {
                taxon = coding(comp.getObject("valueCodeableConcept"), NCBI_TAXON) ?: taxon
            }

            val valNum = q["value"]
            val hasNumber = JsonHelpers.tryGetNumber(valNum) != null
            val unit = q.getNonEmptyText("code") ?: q.getNonEmptyText("unit")
            val ucum = !q.containsKey("system") || q["system"] == null || q["system"] == UCUM
            val status = o.getStringValue("status")
            val effective = o.getNonEmptyText("effectiveDateTime")

            observations.add(
                linkedMapOf(
                    "resourceId" to "$prefix-${offset + 1}",
                    "fhirId" to o["id"],
                    "code" to lc?.get("code"),
                    "loincDisplay" to lc?.get("display"),
                    "display" to (code.getNonEmptyText("text") ?: lc?.getNonEmptyText("display") ?: "Unknown"),
                    "valueQuantity" to valNum,
                    "comparator" to q["comparator"],
                    "unit" to unit,
                    "ucum" to ucum,
                    "referenceLow" to range.getObject("low")?.get("value"),
                    "referenceHigh" to range.getObject("high")?.get("value"),
                    "referenceText" to range["text"],
                    "effectiveDate" to o["effectiveDateTime"],
                    "category" to (category?.getStringValue("code") ?: "laboratory"),
                    "status" to status,
                    "sourceKind" to extValue(o, "source-kind"),
                    "sourceLine" to extValue(o, "source-line"),
                    "ocrConfidence" to extValue(o, "ocr-confidence"),
                    "verifiedByPatientAt" to extValue(o, "verified-by-patient"),
                    "originalReading" to extValue(o, "original-reading"),
                    "unmappedReason" to if (lc == null) unmappedReason(code) else null,
                    "performer" to performer,
                    "taxonCode" to taxon?.get("code"),
                    "taxonDisplay" to taxon?.get("display"),
                    "hubEligible" to (
                        status == "preliminary" &&
                            lc?.getNonEmptyText("code") != null &&
                            hasNumber &&
                            unit != null &&
                            ucum &&
                            effective != null
                        ),
                )
            )
        }

        return ParsedReport(
            patientId = patientId,
            reportId = rid,
            report = report,
            document = document,
            provenance = provenance,
            observations = collapseRepeats(observations),
            patient = patient,
        )
    }

    fun patientAttributes(patient: Map<String, Any?>): MutableMap<String, Any?> {
        val attrs = LinkedHashMap<String, Any?>()
        val date = patient.getStringValue("birthDate")
        if (date != null && date.length >= 4) {
            val year = date.substring(0, 4).toLongOrNull()
            if (year != null && year in 1900..2100) {
                attrs["birthYear"] = year
            }
        }
        val gender = patient.getStringValue("gender")
        if (gender != null && gender in VALID_GENDERS) {
            attrs["gender"] = gender
        }
        return attrs
    }

    fun collapseRepeats(rows: List<MutableMap<String, Any?>>): MutableList<MutableMap<String, Any?>> {
        val kept = ArrayList<MutableMap<String, Any?>>()
        val seen = HashMap<String, Int>()
        for (row in rows) {
            if (JsonHelpers.tryGetNumber(row["valueQuantity"]) != null) {
                fold(row, kept, seen)
            } else {
                kept.add(row)
            }
        }
        return kept
    }

    private fun fold(
        row: MutableMap<String, Any?>,
        kept: MutableList<MutableMap<String, Any?>>,
        seen: MutableMap<String, Int>,
    ) {
        val fields = listOf("display", "code", "taxonCode", "valueQuantity", "comparator", "unit", "effectiveDate")
        val key = fields.joinToString("\u001f") { JsonHelpers.toPlainString(row[it]) }
        val existing = seen[key]
        if (existing != null) {
            val prev = (kept[existing]["repeatedOnReport"] as? Number)?.toLong() ?: 1L
            kept[existing]["repeatedOnReport"] = prev + 1L
        } else {
            seen[key] = kept.size
            kept.add(row)
        }
    }

    fun parseWearables(
        bundle: Map<String, Any?>,
        patientId: String,
    ): Pair<MutableList<MutableMap<String, Any?>>, MutableList<SkippedItem>> {
        val rows = ArrayList<MutableMap<String, Any?>>()
        val skipped = ArrayList<SkippedItem>()
        val seen = HashSet<String>()

        val entries = bundle.getObjects("entry")
        entries.forEachIndexed { offset, entry ->
            val o = entry.getObject("resource") ?: emptyMap()
            if (o.getStringValue("resourceType") != "Observation") return@forEachIndexed
            val rid = o.getNonEmptyText("id") ?: "#${offset + 1}"

            if (o.getStringValue("status") != "final") {
                skipped.add(SkippedItem(rid, "a device value is sent as final"))
                return@forEachIndexed
            }

            val codeObj = o.getObject("code")
            val lc = coding(codeObj, LOINC)
            val code = lc?.getStringValue("code")
            val spec = if (code != null) WEARABLE_METRICS[code] else null
            if (code == null || spec == null) {
                skipped.add(SkippedItem(rid, "not a device metric Klarbefund sends"))
                return@forEachIndexed
            }

            val q = o.getObject("valueQuantity") ?: emptyMap()
            val rawVal = q["value"]
            val num = JsonHelpers.tryGetNumber(rawVal)
            if (num == null || q.getStringValue("system") != UCUM || q.getStringValue("code") != spec.unit) {
                skipped.add(SkippedItem(rid, "a number in ${spec.unit} (UCUM) is required"))
                return@forEachIndexed
            }
            if (num < spec.min || num > spec.max) {
                skipped.add(SkippedItem(rid, "the value is not plausible"))
                return@forEachIndexed
            }

            val period = o.getObject("effectivePeriod") ?: emptyMap()
            val start = period.getNonEmptyText("start")
            val end = period.getNonEmptyText("end")
            if (start == null || end == null || end < start) {
                skipped.add(SkippedItem(rid, "a week (effectivePeriod start and end) is required"))
                return@forEachIndexed
            }

            val dayPrefix = if (start.length >= 10) start.substring(0, 10) else start
            val key = "$code-$dayPrefix"
            if (!seen.add(key)) {
                skipped.add(SkippedItem(rid, "the same metric and week twice"))
                return@forEachIndexed
            }

            val category = coding(o.getObjects("category").firstOrNull(), OBSERVATION_CATEGORY)
            rows.add(
                linkedMapOf(
                    "resourceId" to "$patientId-wear-$key",
                    "fhirId" to o["id"],
                    "code" to code,
                    "loincDisplay" to lc["display"],
                    "display" to (codeObj?.getNonEmptyText("text") ?: lc.getStringValue("display")),
                    "valueQuantity" to rawVal,
                    "unit" to spec.unit,
                    "effectiveStart" to start,
                    "effectiveDate" to end,
                    "category" to (category?.getStringValue("code") ?: "vital-signs"),
                    "status" to "final",
                    "sourceKind" to WEARABLE_SOURCE_KIND,
                    "performer" to o.getObject("device")?.get("display"),
                    "note" to o.getObjects("note").firstOrNull()?.get("text"),
                    "hubEligible" to true,
                )
            )
        }

        return rows to skipped
    }
}
