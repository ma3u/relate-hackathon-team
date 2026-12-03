package red.mabu.klarbefund.healthgraph

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test
import java.io.File

class FhirAndJsonParityTest {
    private fun findRepoRoot(): File {
        var dir: File? = File(".").canonicalFile
        while (dir != null) {
            if (File(dir, "health_graph/schema.cypher").isFile && File(dir, "fixtures/fhir").isDirectory) {
                return dir
            }
            dir = dir.parentFile
        }
        error("Could not locate repository root from ${File(".").canonicalPath}")
    }

    private val repoRoot: File by lazy { findRepoRoot() }
    private val fhirDir: File by lazy { File(repoRoot, "fixtures/fhir") }
    private val goldenPath: File by lazy { File(fhirDir, "2026-09-04-praxis-muster.json") }
    private val wearablesPath: File by lazy { File(repoRoot, "fixtures/apple-health-weekly.json") }

    @Test
    fun goldenBundleMatchesHubAndPythonContract() {
        val parsed = FhirParser.parseBundle(FhirParser.loadBundle(goldenPath.readBytes()))
        assertEquals("example-patient", parsed.patientId)
        assertEquals("rpt-2026-09-04", parsed.reportId)
        assertEquals(7, parsed.observations.size)
        assertEquals(6, parsed.hubReady)
        assertEquals("example-patient-rpt-2026-09-04-1", parsed.observations[0]["resourceId"])

        val hba1c = parsed.observations.single { it["code"] == "4548-4" }
        assertEquals(5.4, JsonHelpers.tryGetNumber(hba1c["valueQuantity"])!!, 0.0001)
        assertEquals("%", hba1c["unit"])
        assertEquals("ocr-transcribed", hba1c["sourceKind"])
        assertEquals("2026-09-05T08:01:00Z", hba1c["verifiedByPatientAt"])

        val microbe = parsed.observations.single { it["display"] == "Akkermansia muciniphila" }
        assertNull(microbe["code"])
        assertTrue(microbe["unmappedReason"].toString().contains("NCBI Taxonomy"))
        assertEquals("239935", microbe["taxonCode"])
        assertEquals(false, microbe["hubEligible"])
    }

    @Test
    fun deterministicFallbackReportIdsMatchPythonAndCSharp() {
        val expected = listOf(
            "2026-03-12-labor-beispielstadt.json" to "rpt-5ab49633f448",
            "2026-06-10-praxis-muster.json" to "rpt-fc11d51dd45b",
            "2026-09-04-praxis-muster.json" to "rpt-24dba7bd0575",
        )
        for ((fileName, expectedId) in expected) {
            val bundle = FhirParser.loadBundle(File(fhirDir, fileName).readBytes())
            bundle.remove("identifier")
            assertEquals(expectedId, FhirParser.parseBundle(bundle).reportId)
        }
    }

    @Test
    fun loadBundleAcceptsWrappedAndRejectsNonBundle() {
        val raw = goldenPath.readText()
        val wrapped = """{"bundle": $raw}""".toByteArray(Charsets.UTF_8)
        val parsed = FhirParser.parseBundle(FhirParser.loadBundle(wrapped), reportId = "3f2a")
        assertEquals("3f2a", parsed.reportId)
        assertEquals("example-patient-3f2a-1", parsed.observations[0]["resourceId"])

        try {
            FhirParser.loadBundle("""{"resourceType": "Patient", "id": "p"}""".toByteArray())
            fail("Expected HealthGraphException for non-Bundle")
        } catch (_: HealthGraphException) {
            // Expected
        }
    }

    @Test
    fun wearablesFixtureAndRefusalRulesMatchContract() {
        val (rows, skipped) = FhirParser.parseWearables(FhirParser.loadBundle(wearablesPath.readBytes()), "p")
        assertEquals(16, rows.size)
        assertTrue(skipped.isEmpty())
        assertTrue(rows.all { it["sourceKind"] == FhirParser.WEARABLE_SOURCE_KIND })

        fun obs(
            id: String,
            status: String = "final",
            code: String = "40443-4",
            unit: String = "/min",
            value: Double = 58.0,
            start: String = "2026-10-12T00:00:00Z",
            end: String = "2026-10-19T00:00:00Z",
        ): MutableMap<String, Any?> = linkedMapOf(
            "resource" to linkedMapOf(
                "resourceType" to "Observation",
                "id" to id,
                "status" to status,
                "code" to linkedMapOf(
                    "coding" to listOf(
                        linkedMapOf("system" to FhirParser.LOINC, "code" to code, "display" to "Resting heart rate"),
                    )
                ),
                "effectivePeriod" to linkedMapOf("start" to start, "end" to end),
                "valueQuantity" to linkedMapOf("value" to value, "system" to FhirParser.UCUM, "code" to unit),
            )
        )

        val synthetic = linkedMapOf<String, Any?>(
            "resourceType" to "Bundle",
            "entry" to listOf(
                obs("ok-1"),
                obs("dup-1"),
                obs("nonfinal-1", status = "preliminary"),
                obs("unknown-metric", code = "4548-4", unit = "%", value = 5.4),
                obs("bad-unit", unit = "bpm"),
                obs("implausible-1", value = 999.0),
                obs("bad-period", start = "2026-10-19T00:00:00Z", end = "2026-10-12T00:00:00Z"),
            ),
        )
        val (valid, rejected) = FhirParser.parseWearables(synthetic, "p")
        assertEquals(1, valid.size)
        assertEquals("p-wear-40443-4-2026-10-12", valid[0]["resourceId"])
        assertEquals(6, rejected.size)
        assertEquals(
            setOf("dup-1", "nonfinal-1", "unknown-metric", "bad-unit", "implausible-1", "bad-period"),
            rejected.mapNotNull { it.id }.toSet(),
        )
    }

    @Test
    fun pythonDumpsMatchesCanonicalSerialization() {
        val input = linkedMapOf<String, Any?>(
            "z" to 5.0,
            "a" to listOf("M\u00e4rz", 12L, false, null),
            "m" to linkedMapOf("b" to 1L, "a" to 5.4),
        )
        assertEquals(
            """{"a": ["M\u00e4rz", 12, false, null], "m": {"a": 5.4, "b": 1}, "z": 5.0}""",
            JsonHelpers.pythonDumps(input),
        )
        assertFalse(JsonHelpers.pythonDumps(input).isBlank())
    }

    @Test
    fun exporterRoundTripsGoldenReportAndWearablesThroughFhirParser() {
        val original = FhirParser.parseBundle(FhirParser.loadBundle(goldenPath.readBytes()))
        val wearables = FhirParser.parseWearables(FhirParser.loadBundle(wearablesPath.readBytes()), original.patientId).first

        val store = HealthStore(object : GraphSession {
            override fun query(cypher: String, params: Map<String, Any?>?): List<Map<String, Any?>> = when {
                cypher.contains("MATCH (p:Patient)-[:HAS_DIAGNOSTIC_REPORT]->(dr:DiagnosticReport)") -> listOf(
                    linkedMapOf<String, Any?>(
                        "patientId" to original.patientId,
                        "birthYear" to original.patient["birthYear"],
                        "gender" to original.patient["gender"],
                        "reportResourceId" to original.report["resourceId"],
                        "reportId" to original.reportId,
                        "fhirId" to original.report["fhirId"],
                        "status" to original.report["status"],
                        "code" to original.report["code"],
                        "title" to original.report["title"],
                        "effectiveDate" to original.report["effectiveDate"],
                        "issued" to original.report["issued"],
                        "performer" to original.report["performer"],
                    )
                )
                cypher.contains("OPTIONAL MATCH (dr)-[:DERIVED_FROM]->(doc:DocumentReference)") -> listOf(
                    linkedMapOf<String, Any?>(
                        "docFhirId" to original.document?.get("fhirId"),
                        "docTitle" to original.document?.get("title"),
                        "docCreated" to original.document?.get("created"),
                        "provRecorded" to original.provenance?.get("recorded"),
                        "provActivity" to original.provenance?.get("activity"),
                        "provAgent" to original.provenance?.get("agent"),
                    )
                )
                cypher.contains("-[:HAS_RESULT]->(o:Observation)") -> original.observations
                cypher.contains("o:Observation {sourceReport:") -> wearables.map { w ->
                    LinkedHashMap(w).apply { this["patientId"] = original.patientId }
                }
                else -> emptyList()
            }

            override fun <T> transaction(block: (GraphSession) -> T): T = block(this)
            override fun checkpoint() = Unit
            override fun close() = Unit
        })

        val exportedReports = FhirBundleExporter.exportAllReports(store)
        assertEquals(1, exportedReports.size)
        val roundTripped = FhirParser.parseBundle(FhirParser.loadBundle(exportedReports[0].jsonBytes))
        assertEquals(original.patientId, roundTripped.patientId)
        assertEquals(original.reportId, roundTripped.reportId)
        assertEquals(original.observations.size, roundTripped.observations.size)
        assertEquals(original.hubReady, roundTripped.hubReady)

        val exportedWear = FhirBundleExporter.exportWearables(store)
        assertNotNull(exportedWear)
        val (roundWear, skipped) = FhirParser.parseWearables(
            FhirParser.loadBundle(exportedWear!!.jsonBytes),
            original.patientId,
        )
        assertEquals(16, roundWear.size)
        assertTrue(skipped.isEmpty())
    }
}
