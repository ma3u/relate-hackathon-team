package red.mabu.klarbefund.healthgraph

import red.mabu.klarbefund.healthgraph.generated.Cypher
import red.mabu.klarbefund.healthgraph.generated.KnowledgeData
import red.mabu.klarbefund.healthgraph.generated.ProtocolData
import red.mabu.klarbefund.healthgraph.generated.Queries
import java.io.Closeable
import java.io.File
import java.io.FileNotFoundException

data class GraphCountsSummary(
    val patients: Int,
    val reports: Int,
    val values: Int,
    val weeks: Int,
    val measurements: Int,
    val loincCodes: Int,
    val ranges: Int,
    val risks: Int,
    val studies: Int,
    val questions: Int,
) {
    val hasData: Boolean
        get() = values > 0 || weeks > 0

    companion object {
        val EMPTY = GraphCountsSummary(0, 0, 0, 0, 0, 0, 0, 0, 0, 0)
    }
}

class HealthStore(private val session: GraphSession) : Closeable {
    companion object {
        fun open(
            path: String,
            readOnly: Boolean = false,
            factory: GraphSessionFactory = RelateGraphSessionFactory,
        ): HealthStore {
            val file = File(path).absoluteFile
            if (readOnly && !file.exists()) {
                throw FileNotFoundException("Relate store does not exist for read-only open: ${file.path}")
            }
            if (!readOnly) {
                file.parentFile?.mkdirs()
            }
            return HealthStore(factory.open(file.path, readOnly))
        }

        fun statements(script: String): List<String> {
            val stripped = script.replace("\r\n", "\n")
                .split('\n')
                .filterNot { it.trimStart().startsWith("//") }
                .joinToString("\n")
            return stripped.split(';')
                .map { it.trim() }
                .filter { it.isNotEmpty() }
        }
    }

    fun initSchema() {
        for (statement in statements(Cypher.SCHEMA)) {
            session.query(statement)
        }
    }

    fun importReport(parsed: ParsedReport): Int =
        session.transaction { tx ->
            tx.query(Cypher.DELETE_REPORT, mapOf("reportId" to parsed.reportId))
            tx.query(
                Cypher.UPSERT_REPORT,
                mapOf(
                    "patientId" to parsed.patientId,
                    "patient" to parsed.patient,
                    "report" to parsed.report,
                    "document" to parsed.document,
                    "provenance" to parsed.provenance,
                ),
            )
            val stored = tx.query(
                Cypher.UPSERT_OBSERVATIONS,
                mapOf(
                    "patientId" to parsed.patientId,
                    "reportId" to parsed.reportId,
                    "reportResourceId" to parsed.report["resourceId"],
                    "rows" to parsed.observations,
                ),
            )
            tx.query(Cypher.UNLINK_SAME_MEASUREMENTS)
            tx.query(Cypher.LINK_SAME_MEASUREMENTS)
            (stored.firstOrNull()?.get("stored") as? Number)?.toInt() ?: 0
        }

    fun linkSameMeasurements(): Int {
        session.query(Cypher.UNLINK_SAME_MEASUREMENTS)
        val linked = session.query(Cypher.LINK_SAME_MEASUREMENTS)
        return (linked.firstOrNull()?.get("duplicates") as? Number)?.toInt() ?: 0
    }

    /**
     * Replaces the patient's weekly means (same rule as the Hub). Without a single value it keeps the
     * ones it has: iPhone builds before 37 send an empty bundle when Apple Health gives them nothing.
     */
    fun importWearables(patientId: String, rows: List<Map<String, Any?>>): Int {
        if (rows.isEmpty()) return 0
        return session.transaction { tx ->
            val baseParams = mapOf(
                "patientId" to patientId,
                "source" to FhirParser.WEARABLE_SOURCE_REPORT,
            )
            tx.query(Cypher.REPLACE_WEARABLES, baseParams)
            val upsert = LinkedHashMap<String, Any?>(baseParams).apply {
                this["rows"] = rows
            }
            val res = tx.query(Cypher.UPSERT_WEARABLES, upsert)
            (res.firstOrNull()?.get("stored") as? Number)?.toInt() ?: 0
        }
    }

    fun singlePatient(fallback: String = "meinbefund-local"): String {
        val res = session.query("MATCH (p:Patient) RETURN p.id AS id")
        if (res.size == 1) {
            val id = res[0]["id"] as? String
            if (!id.isNullOrEmpty()) return id
        }
        return fallback
    }

    fun omopTransform(): Map<String, Int> {
        val counts = LinkedHashMap<String, Int>()
        for (statement in statements(Cypher.OMOP)) {
            val res = session.query(statement)
            val first = res.firstOrNull() ?: continue
            for ((col, raw) in first) {
                val n = JsonHelpers.tryGetNumber(raw)
                if (n != null) {
                    counts[col] = n.toInt()
                }
            }
        }
        return counts
    }

    fun receiveReport(bundle: Map<String, Any?>, reportId: String? = null): Pair<Int, ParsedReport> {
        val parsed = FhirParser.parseBundle(bundle, reportId)
        val stored = importReport(parsed)
        omopTransform()
        return stored to parsed
    }

    fun receiveWearables(bundle: Map<String, Any?>): Pair<Int, List<SkippedItem>> {
        val patient = singlePatient()
        val (rows, skipped) = FhirParser.parseWearables(bundle, patient)
        val stored = importWearables(patient, rows)
        omopTransform()
        return stored to skipped
    }

    fun seedKnowledge(force: Boolean = false): Map<String, Int> {
        val check = session.query("MATCH (k:Knowledge {id: 'health-graph'}) RETURN k.fingerprint AS f")
        val current = check.firstOrNull()?.get("f")?.let { JsonHelpers.toPlainString(it) }
        if (current == KnowledgeData.FINGERPRINT && !force) {
            return emptyMap()
        }

        val data = JsonHelpers.parseObject(KnowledgeData.loadJson())
        val counts = LinkedHashMap<String, Int>()
        val steps = listOf(
            Cypher.SEED_RISKS to "risks",
            Cypher.SEED_SCORES to "scores",
            Cypher.SEED_MARKERS to "markers",
            Cypher.SEED_PRUNE_RANGES to "rangeIds",
            Cypher.SEED_RANGES to "ranges",
            Cypher.SEED_RANGE_SOURCES to "rangeSources",
            Cypher.SEED_STUDIES to "studies",
            Cypher.SEED_STUDY_CITATIONS to "citations",
            Cypher.SEED_STUDY_MARKERS to "examines",
            Cypher.SEED_STUDY_SCORES to "informs",
            Cypher.SEED_RISK_LINKS to "links",
            Cypher.SEED_STUDY_RISKS to "about",
            Cypher.SEED_STUDY_AFTER_CUTOFF to "afterCutoff",
            Cypher.SEED_STUDY_DISAGREES to "disagrees",
            Cypher.SEED_QUESTIONS to "questions",
            Cypher.SEED_STUDY_QUESTIONS to "bearsOn",
        )
        for ((stmt, key) in steps) {
            val res = session.query(stmt, mapOf(key to data[key]))
            val first = res.firstOrNull() ?: continue
            for ((col, raw) in first) {
                val n = JsonHelpers.tryGetNumber(raw)
                if (n != null) counts[col] = n.toInt()
            }
        }
        session.query(
            Cypher.SEED_VERSION,
            mapOf(
                "fingerprint" to KnowledgeData.FINGERPRINT,
                "rangesSource" to KnowledgeData.RANGES_SOURCE,
            ),
        )
        return counts
    }

    fun seedProtocols(force: Boolean = false): Map<String, Int> {
        val data = JsonHelpers.parseObject(ProtocolData.loadJson())
        val category = data.getObject("category") ?: emptyMap()
        val check = session.query(
            "MATCH (c:AnamnesisCategory {id: \$id}) RETURN c.version AS v",
            mapOf("id" to category["id"]),
        )
        val current = check.firstOrNull()?.get("v")?.let { JsonHelpers.toPlainString(it) }
        if (current == ProtocolData.VERSION && !force) {
            return emptyMap()
        }

        val rows = data.getObjects("rows")
        val itemRows = rows.flatMap { it.getObjects("items") }

        return session.transaction { tx ->
            val codes = tx.query(
                Cypher.PROTOCOL_SEED_CATEGORY,
                mapOf(
                    "category" to category,
                    "snomed" to data["snomed"],
                    "version" to ProtocolData.VERSION,
                ),
            )
            val links = tx.query(
                Cypher.PROTOCOL_SEED_PROTOCOLS,
                mapOf(
                    "categoryId" to category["id"],
                    "protocols" to rows,
                ),
            )
            tx.query(Cypher.PROTOCOL_SEED_LOINC, mapOf("protocols" to rows))
            tx.query(Cypher.PROTOCOL_SEED_SNOMED, mapOf("protocols" to rows))
            val answerCodes = tx.query(Cypher.PROTOCOL_SEED_ITEMS, mapOf("protocols" to rows))
            tx.query(
                Cypher.PROTOCOL_SEED_ITEM_LOINC,
                mapOf("items" to itemRows.filter { !it.getNonEmptyText("loinc").isNullOrEmpty() }),
            )
            tx.query(
                Cypher.PROTOCOL_SEED_ITEM_SNOMED,
                mapOf("items" to itemRows.filter { !it.getNonEmptyText("snomed").isNullOrEmpty() }),
            )
            linkedMapOf(
                "protocols" to rows.size,
                "items" to itemRows.size,
                "snomedCodes" to ((codes.firstOrNull()?.get("codes") as? Number)?.toInt() ?: 0),
                "riskLinks" to ((links.firstOrNull()?.get("links") as? Number)?.toInt() ?: 0),
                "answerCodes" to ((answerCodes.firstOrNull()?.get("links") as? Number)?.toInt() ?: 0),
            )
        }
    }

    fun questionsForMe(year: Int): List<Map<String, String>> =
        rowsRaw(Cypher.GUIDELINE_QUESTIONS_FOR_ME, mapOf("year" to year.toLong()))

    fun run(queryName: String, parameters: Map<String, Any?>? = null): List<Map<String, Any?>> {
        val query = Queries.ALL[queryName] ?: throw HealthGraphException("unknown query $queryName")
        return session.query(query.cypher, parameters).map(::materializeRow)
    }

    fun rows(queryName: String, parameters: Map<String, Any?>? = null): List<Map<String, String>> =
        run(queryName, parameters).map { row ->
            row.mapValues { (_, v) -> JsonHelpers.toPlainString(v) }
        }

    fun rowsRaw(cypher: String, parameters: Map<String, Any?>? = null): List<Map<String, String>> =
        queryObjects(cypher, parameters).map { row ->
            row.mapValues { (_, v) -> JsonHelpers.toPlainString(v) }
        }

    fun queryObjects(cypher: String, parameters: Map<String, Any?>? = null): List<Map<String, Any?>> =
        session.query(cypher, parameters).map(::materializeRow)

    fun count(label: String): Int {
        if (label.isEmpty() || !label.all { it.isLetterOrDigit() || it == '_' }) {
            throw HealthGraphException("invalid label identifier")
        }
        val res = session.query("MATCH (n:$label) RETURN count(n) AS n")
        return (res.firstOrNull()?.get("n") as? Number)?.toInt() ?: 0
    }

    fun countsSummary(): GraphCountsSummary {
        val stats = LinkedHashMap<String, Int>()
        for (row in run("stats")) {
            val label = JsonHelpers.toPlainString(row["label"])
            val count = (row["n"] as? Number)?.toInt() ?: 0
            stats[label] = count
        }
        val labObs = (queryObjects(
            "MATCH (o:Observation) WHERE o.sourceReport IS NULL OR o.sourceReport <> \$w RETURN count(o) AS n",
            mapOf("w" to FhirParser.WEARABLE_SOURCE_REPORT),
        ).firstOrNull()?.get("n") as? Number)?.toInt() ?: 0
        val wearObs = (queryObjects(
            "MATCH (o:Observation {sourceReport: \$w}) RETURN count(o) AS n",
            mapOf("w" to FhirParser.WEARABLE_SOURCE_REPORT),
        ).firstOrNull()?.get("n") as? Number)?.toInt() ?: 0

        return GraphCountsSummary(
            patients = stats["Patient"] ?: 0,
            reports = stats["DiagnosticReport"] ?: 0,
            values = labObs,
            weeks = wearObs,
            measurements = stats["OMOPMeasurement"] ?: 0,
            loincCodes = stats["LoincCode"] ?: 0,
            ranges = stats["ReferenceRange"] ?: 0,
            risks = stats["HealthRisk"] ?: 0,
            studies = stats["Study"] ?: 0,
            questions = stats["ClinicalQuestion"] ?: 0,
        )
    }

    fun checkpoint() {
        session.checkpoint()
    }

    override fun close() {
        session.close()
    }

    private fun materializeRow(row: Map<String, Any?>): Map<String, Any?> {
        val out = LinkedHashMap<String, Any?>(row.size)
        for ((k, v) in row) {
            out[k] = JsonHelpers.normalizeValue(v)
        }
        return out
    }
}
