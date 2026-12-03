package red.mabu.klarbefund.ingest

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import red.mabu.klarbefund.healthgraph.FhirParser
import red.mabu.klarbefund.healthgraph.JsonHelpers

class LabReportOcrParserTest {
    @Test
    fun parsesGermanAndEnglishLabPrintoutAndExportsValidFhirBundle() {
        val sampleText = """
            Gemeinschaftspraxis Musterstadt
            Befunddatum: 04.09.2026
            Parameter        Ergebnis   Einheit   Referenzbereich
            LDL-Cholesterin  141        mg/dl     < 116
            HbA1c            5,4        %         4,0 - 6,0
            NT-proBNP        1.240      pg/ml     < 125
            Ferritin         <10        ug/l      30 - 400
            CRP              0,31       mg/dl     Erw. unter 0,5
            Akkermansia muciniphila  3,2  %
            Körpergewicht    80         kg
        """.trimIndent()

        val draft = LabReportOcrParser.parseText(sampleText, documentTitle = "praxis-muster.pdf")
        assertEquals("2026-09-04", draft.effectiveDate)
        assertEquals("Gemeinschaftspraxis Musterstadt", draft.performer)
        assertEquals(7, draft.observations.size)

        val ldl = draft.observations[0]
        assertEquals("2089-1", ldl.loincCode)
        assertEquals("141", ldl.valueText)
        assertEquals("mg/dL", ldl.unit)

        val hba1c = draft.observations[1]
        assertEquals("4548-4", hba1c.loincCode)
        assertEquals("5.4", hba1c.valueText)
        assertEquals("%", hba1c.unit)

        val probnp = draft.observations[2]
        assertEquals("33762-6", probnp.loincCode)
        assertEquals("1240", probnp.valueText)
        assertEquals("pg/mL", probnp.unit)

        val ferritin = draft.observations[3]
        assertEquals("2276-4", ferritin.loincCode)
        assertEquals("<", ferritin.comparator)
        assertEquals("10", ferritin.valueText)
        assertEquals("ug/L", ferritin.unit)

        val crp = draft.observations[4]
        assertEquals("1988-5", crp.loincCode)
        assertEquals("0.31", crp.valueText)

        val unmapped = draft.observations[5]
        assertNull(unmapped.loincCode)
        assertFalse(unmapped.isMapped)

        val weight = draft.observations[6]
        assertEquals("29463-7", weight.loincCode)
        assertEquals("kg", weight.unit)

        // Simulate patient editing LDL from 141 to 139 during review
        val editedDraft = draft.copy(
            observations = draft.observations.mapIndexed { idx, obs ->
                if (idx == 0) obs.copy(valueText = "139") else obs
            },
        )
        val verifiedAt = "2026-09-05T08:01:00Z"
        val bundleJson = LabReportOcrParser.toFhirBundleJson(
            draft = editedDraft,
            patientId = "example-patient",
            verifiedAtIso = verifiedAt,
        )
        val parsed = FhirParser.parseBundle(FhirParser.loadBundle(bundleJson))

        assertEquals(7, parsed.observations.size)
        assertEquals(1, parsed.unmapped.size)
        assertEquals(6, parsed.hubReady)

        val ldlRow = parsed.observations[0]
        assertEquals(139.0, JsonHelpers.tryGetNumber(ldlRow["valueQuantity"])!!, 0.001)
        assertEquals("141 mg/dL", ldlRow["originalReading"])
        assertEquals(verifiedAt, ldlRow["verifiedByPatientAt"])
        assertEquals("ocr-transcribed", ldlRow["sourceKind"])

        val unmappedRow = parsed.observations[5]
        assertNull(unmappedRow["code"])
        assertNotNull(unmappedRow["unmappedReason"])
        assertTrue(unmappedRow["unmappedReason"].toString().contains("Not coded"))
    }

    @Test
    fun localizedNumbersReadGermanThousandsButNeverALeadingZeroGroup() {
        assertEquals(0.85, LabReportOcrParser.parseLocalizedNumber("0.850")!!, 1e-9)
        assertEquals(1020.0, LabReportOcrParser.parseLocalizedNumber("1.020")!!, 1e-9)
        assertEquals(1240.0, LabReportOcrParser.parseLocalizedNumber("1.240")!!, 1e-9)
        assertEquals(1240.5, LabReportOcrParser.parseLocalizedNumber("1.240,5")!!, 1e-9)
        assertEquals(1234567.0, LabReportOcrParser.parseLocalizedNumber("1.234.567")!!, 1e-9)
        assertEquals(5.4, LabReportOcrParser.parseLocalizedNumber("5,4")!!, 1e-9)
        assertEquals(0.31, LabReportOcrParser.parseLocalizedNumber("0,31")!!, 1e-9)
        assertEquals(1240.0, LabReportOcrParser.parseLocalizedNumber("1240")!!, 1e-9)
        assertNull(LabReportOcrParser.parseLocalizedNumber(""))
        assertNull(LabReportOcrParser.parseLocalizedNumber("abc"))
    }

    @Test
    fun ocrLineWithLeadingZeroDecimalKeepsItsValue() {
        val draft = LabReportOcrParser.parseText(
            """
            Befunddatum: 04.09.2026
            Kreatinin        0.850      mg/dl     0,5 - 1,2
            """.trimIndent(),
        )
        assertEquals(1, draft.observations.size)
        assertEquals("0.85", draft.observations[0].valueText)
        assertEquals(0.85, draft.observations[0].editedValueOrNull()!!, 1e-9)
    }

    @Test
    fun analyteDictionarySelectsUnitSpecificLoincs() {
        val mgDl = AnalyteDictionary.match("LDL-Cholesterin", "mg/dl")
        assertEquals("2089-1", mgDl?.loincCode)
        val mmolL = AnalyteDictionary.match("LDL-Cholesterin", "mmol/L")
        assertEquals("22748-8", mmolL?.loincCode)

        val hba1cPct = AnalyteDictionary.match("HbA1c", "%")
        assertEquals("4548-4", hba1cPct?.loincCode)
        val hba1cMmol = AnalyteDictionary.match("HbA1c", "mmol/mol")
        assertEquals("59261-8", hba1cMmol?.loincCode)

        assertNull(AnalyteDictionary.match("Unknown Microbiome Taxon XYZ", "%"))
    }

    @Test
    fun analytesFromOtherSpecimensDoNotBorrowSerumLoincs() {
        assertNull(AnalyteDictionary.match("Kreatinin (Urin)", "mg/dl"))
        assertNull(AnalyteDictionary.match("Glucose im Urin", "mg/dl"))
        assertNull(AnalyteDictionary.match("Glucose Urine", "mmol/L"))
        assertNull(AnalyteDictionary.match("Kreatinin im Sammelurin", "mg/dl"))
        assertNull(AnalyteDictionary.match("Glucose (Liquor)", "mg/dl"))
        assertNull(AnalyteDictionary.match("Glucose CSF", "mg/dl"))
        assertNull(AnalyteDictionary.match("Haemoglobin im Stuhl", "ug/g"))
        assertNull(AnalyteDictionary.match("Glucose 24h-Urin", "mmol/L"))

        // A serum qualifier, or none, still maps to the serum code
        assertEquals("2160-0", AnalyteDictionary.match("Kreatinin (Serum)", "mg/dl")?.loincCode)
        assertEquals("2160-0", AnalyteDictionary.match("Kreatinin", "mg/dl")?.loincCode)
        assertEquals("2345-7", AnalyteDictionary.match("Glucose nüchtern", "mg/dl")?.loincCode)

        // The OCR draft keeps such a line, unmapped, for the review dialog
        val draft = LabReportOcrParser.parseText(
            """
            Befunddatum: 04.09.2026
            Kreatinin (Urin)  85         mg/dl
            Kreatinin         0,9        mg/dl     0,5 - 1,2
            """.trimIndent(),
        )
        assertEquals(2, draft.observations.size)
        assertNull(draft.observations[0].loincCode)
        assertFalse(draft.observations[0].isMapped)
        assertEquals("2160-0", draft.observations[1].loincCode)
    }

    @Test
    fun loincFollowsTheUnitAndAnUnknownUnitLeavesItUnset() {
        // No unit read: the default unit and its code
        val noUnit = AnalyteDictionary.match("Apo B", null)
        assertEquals("1884-6", noUnit?.loincCode)
        assertEquals("mg/dL", noUnit?.canonicalUnit)

        // g/L is a mass concentration like mg/dL, so the [Mass/volume] code still holds
        assertEquals("1884-6", AnalyteDictionary.match("Apo B", "g/l")?.loincCode)

        // A molar unit does not fit a [Mass/volume] code: known analyte, no code, needs review
        val apoBMolar = AnalyteDictionary.match("Apo B", "nmol/l")
        assertNotNull(apoBMolar)
        assertEquals("apolipoprotein-b", apoBMolar!!.analyteKey)
        assertNull(apoBMolar.loincCode)
        assertNull(apoBMolar.loincDisplay)
        assertNull(AnalyteDictionary.match("Glucose", "U/L")?.loincCode)
        assertNull(AnalyteDictionary.match("HbA1c", "mg/dl")?.loincCode)

        // The display follows the chosen code
        val ldlMolar = AnalyteDictionary.match("LDL-Cholesterin", "mmol/l")
        assertEquals("22748-8", ldlMolar?.loincCode)
        assertEquals("Cholesterol in LDL [Moles/volume] in Serum or Plasma", ldlMolar?.loincDisplay)
        val ldlMass = AnalyteDictionary.match("LDL-Cholesterin", "mg/dl")
        assertEquals("Cholesterol in LDL [Mass/volume] in Serum or Plasma", ldlMass?.loincDisplay)
        val calcium = AnalyteDictionary.match("Calcium", null)
        assertEquals("2000-8", calcium?.loincCode)
        assertEquals("Calcium [Moles/volume] in Serum or Plasma", calcium?.loincDisplay)
        assertEquals(
            "Hemoglobin A1c/Hemoglobin.total standardized per IFCC-RMP for CDT in Blood",
            AnalyteDictionary.match("HbA1c", "mmol/mol")?.loincDisplay,
        )
        assertTrue(AnalyteDictionary.unitLoincsWithoutDisplay().isEmpty())

        // An OCR line in an unknown unit stays unmapped in the draft and in the FHIR export
        val draft = LabReportOcrParser.parseText(
            """
            Befunddatum: 04.09.2026
            Apolipoprotein B  95         nmol/l
            LDL-Cholesterin   3,6        mmol/l
            """.trimIndent(),
        )
        assertEquals(2, draft.observations.size)
        assertNull(draft.observations[0].loincCode)
        assertEquals("22748-8", draft.observations[1].loincCode)
        assertEquals("Cholesterol in LDL [Moles/volume] in Serum or Plasma", draft.observations[1].loincDisplay)
        val parsed = FhirParser.parseBundle(
            FhirParser.loadBundle(LabReportOcrParser.toFhirBundleJson(draft, verifiedAtIso = "2026-09-05T08:00:00Z")),
        )
        assertEquals(1, parsed.unmapped.size)
        assertNull(parsed.observations[0]["code"])
        assertEquals("22748-8", parsed.observations[1]["code"])
    }
}
