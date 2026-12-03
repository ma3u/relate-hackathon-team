package red.mabu.klarbefund.ingest

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import red.mabu.klarbefund.healthgraph.FhirParser
import red.mabu.klarbefund.healthgraph.JsonHelpers
import java.time.Instant

class WearableWeeklyAggregatorTest {
    @Test
    fun aggregatesAllFourteenMetricsAndPassesFhirParserWithoutSkippedRows() {
        val monday = Instant.parse("2026-08-31T08:00:00Z")
        val tuesday = Instant.parse("2026-09-01T08:00:00Z")

        val samples = WearableSampleSet(
            restingHeartRateBpm = listOf(
                TimedValueSample(monday, 56.0),
                TimedValueSample(tuesday, 60.0),
            ),
            hrvRmssdMs = listOf(
                TimedValueSample(monday, 48.0),
                TimedValueSample(tuesday, 52.0),
            ),
            steps = listOf(
                IntervalValueSample(monday, monday.plusSeconds(3600), 6000.0),
                IntervalValueSample(monday.plusSeconds(7200), monday.plusSeconds(10800), 4000.0),
                IntervalValueSample(tuesday, tuesday.plusSeconds(3600), 8000.0),
            ),
            bodyWeightKg = listOf(
                TimedValueSample(monday, 80.2),
                TimedValueSample(tuesday, 79.8),
            ),
            exerciseMinutes = listOf(
                IntervalValueSample(monday, monday.plusSeconds(2700), 45.0),
                IntervalValueSample(tuesday, tuesday.plusSeconds(1500), 25.0),
            ),
            vo2Max = listOf(
                TimedValueSample(monday, 43.0),
            ),
            respiratoryRate = listOf(
                TimedValueSample(monday, 14.5),
            ),
            oxygenSaturationPct = listOf(
                TimedValueSample(monday, 98.0),
            ),
            activeCaloriesKcal = listOf(
                IntervalValueSample(monday, monday.plusSeconds(3600), 500.0),
                IntervalValueSample(tuesday, tuesday.plusSeconds(3600), 700.0),
            ),
            bodyFatPct = listOf(
                TimedValueSample(monday, 19.4),
            ),
            sleepSessions = listOf(
                SleepIntervalSample(
                    start = Instant.parse("2026-08-31T22:30:00Z"),
                    end = Instant.parse("2026-09-01T06:00:00Z"),
                    totalMinutes = 450.0,
                    deepMinutes = 90.0,
                    remMinutes = 105.0,
                    lightMinutes = 255.0,
                ),
            ),
        )

        val bundleJson = WearableWeeklyAggregator.buildFhirBundleJson(samples, patientId = "example-patient")
        val (rows, skipped) = FhirParser.parseWearables(FhirParser.loadBundle(bundleJson), "example-patient")

        assertTrue("Expected zero skipped rows, got $skipped", skipped.isEmpty())
        assertEquals(14, rows.size)

        val byLoinc = rows.associateBy { it["code"] as String }
        assertEquals(58.0, JsonHelpers.tryGetNumber(byLoinc.getValue("40443-4")["valueQuantity"])!!, 0.001)
        assertEquals(50.0, JsonHelpers.tryGetNumber(byLoinc.getValue("80404-7")["valueQuantity"])!!, 0.001)
        // Monday total 10000 + Tuesday 8000 => 9000/day mean
        assertEquals(9000.0, JsonHelpers.tryGetNumber(byLoinc.getValue("41950-7")["valueQuantity"])!!, 0.001)
        assertEquals(80.0, JsonHelpers.tryGetNumber(byLoinc.getValue("29463-7")["valueQuantity"])!!, 0.001)
        assertEquals(35.0, JsonHelpers.tryGetNumber(byLoinc.getValue("55411-3")["valueQuantity"])!!, 0.001)
        assertEquals(600.0, JsonHelpers.tryGetNumber(byLoinc.getValue("41981-2")["valueQuantity"])!!, 0.001)
        assertEquals(7.5, JsonHelpers.tryGetNumber(byLoinc.getValue("93832-4")["valueQuantity"])!!, 0.001)
        assertEquals(90.0, JsonHelpers.tryGetNumber(byLoinc.getValue("93831-6")["valueQuantity"])!!, 0.001)
        assertEquals(105.0, JsonHelpers.tryGetNumber(byLoinc.getValue("93829-0")["valueQuantity"])!!, 0.001)
        assertEquals(255.0, JsonHelpers.tryGetNumber(byLoinc.getValue("93830-8")["valueQuantity"])!!, 0.001)
    }

    @Test
    fun implausibleValuesAreFilteredOutBeforeExport() {
        val day = Instant.parse("2026-09-01T08:00:00Z")
        val samples = WearableSampleSet(
            restingHeartRateBpm = listOf(TimedValueSample(day, 999.0)), // max 250
            oxygenSaturationPct = listOf(TimedValueSample(day, 15.0)), // min 50
            bodyWeightKg = listOf(TimedValueSample(day, 75.0)),
        )
        val bundleJson = WearableWeeklyAggregator.buildFhirBundleJson(samples)
        val (rows, skipped) = FhirParser.parseWearables(FhirParser.loadBundle(bundleJson), "example-patient")
        assertTrue(skipped.isEmpty())
        assertEquals(1, rows.size)
        assertEquals("29463-7", rows.single()["code"])
    }
}
