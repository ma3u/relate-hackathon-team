package red.mabu.klarbefund.ingest

import red.mabu.klarbefund.healthgraph.FhirParser
import red.mabu.klarbefund.healthgraph.JsonHelpers
import java.time.DayOfWeek
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneOffset
import java.time.format.DateTimeFormatter
import java.time.temporal.TemporalAdjusters
import kotlin.math.roundToLong

data class TimedValueSample(
    val timestamp: Instant,
    val value: Double,
    val zoneOffset: ZoneOffset? = null,
)

data class IntervalValueSample(
    val start: Instant,
    val end: Instant,
    val value: Double,
    val zoneOffset: ZoneOffset? = null,
)

data class SleepIntervalSample(
    val start: Instant,
    val end: Instant,
    val totalMinutes: Double,
    val deepMinutes: Double = 0.0,
    val remMinutes: Double = 0.0,
    val lightMinutes: Double = 0.0,
    val zoneOffset: ZoneOffset? = null,
)

data class WearableSampleSet(
    val restingHeartRateBpm: List<TimedValueSample> = emptyList(),
    val hrvRmssdMs: List<TimedValueSample> = emptyList(),
    val steps: List<IntervalValueSample> = emptyList(),
    val bodyWeightKg: List<TimedValueSample> = emptyList(),
    val exerciseMinutes: List<IntervalValueSample> = emptyList(),
    val vo2Max: List<TimedValueSample> = emptyList(),
    val respiratoryRate: List<TimedValueSample> = emptyList(),
    val oxygenSaturationPct: List<TimedValueSample> = emptyList(),
    val activeCaloriesKcal: List<IntervalValueSample> = emptyList(),
    val bodyFatPct: List<TimedValueSample> = emptyList(),
    val sleepSessions: List<SleepIntervalSample> = emptyList(),
) {
    val totalRawSamples: Int
        get() = restingHeartRateBpm.size +
            hrvRmssdMs.size +
            steps.size +
            bodyWeightKg.size +
            exerciseMinutes.size +
            vo2Max.size +
            respiratoryRate.size +
            oxygenSaturationPct.size +
            activeCaloriesKcal.size +
            bodyFatPct.size +
            sleepSessions.size
}

/**
 * Pure-Kotlin ISO Monday-Sunday weekly aggregator for Android Health Connect
 * wearable data. Produces FHIR R4 `"collection"` Bundles strictly conforming
 * to [FhirParser.WEARABLE_METRICS] and [FhirParser.parseWearables].
 */
object WearableWeeklyAggregator {
    private data class MetricDescriptor(
        val loincCode: String,
        val display: String,
        val text: String,
        val categoryCode: String,
        val categoryDisplay: String,
    )

    private val descriptors = mapOf(
        "40443-4" to MetricDescriptor("40443-4", "Heart rate Resting", "Resting Heart Rate", "vital-signs", "Vital Signs"),
        "80404-7" to MetricDescriptor("80404-7", "Heart rate variability", "HRV SDNN / RMSSD", "vital-signs", "Vital Signs"),
        "41950-7" to MetricDescriptor("41950-7", "Steps 24 hour Measured", "Steps per day", "activity", "Activity"),
        "29463-7" to MetricDescriptor("29463-7", "Body weight", "Body weight", "vital-signs", "Vital Signs"),
        "55411-3" to MetricDescriptor("55411-3", "Exercise duration", "Exercise minutes per day", "activity", "Activity"),
        "94122-9" to MetricDescriptor("94122-9", "VO2 max", "VO2 max", "vital-signs", "Vital Signs"),
        "9279-1" to MetricDescriptor("9279-1", "Respiratory rate", "Respiratory rate", "vital-signs", "Vital Signs"),
        "59408-5" to MetricDescriptor("59408-5", "Oxygen saturation in Arterial blood by Pulse oximetry", "Oxygen saturation", "vital-signs", "Vital Signs"),
        "41981-2" to MetricDescriptor("41981-2", "Calories burned in 24 hour", "Active energy per day", "activity", "Activity"),
        "41982-0" to MetricDescriptor("41982-0", "Body fat percentage", "Body fat percentage", "vital-signs", "Vital Signs"),
        "93832-4" to MetricDescriptor("93832-4", "Sleep duration", "Sleep hours per day", "activity", "Activity"),
        "93831-6" to MetricDescriptor("93831-6", "Deep sleep duration", "Deep sleep minutes per day", "activity", "Activity"),
        "93829-0" to MetricDescriptor("93829-0", "REM sleep duration", "REM sleep minutes per day", "activity", "Activity"),
        "93830-8" to MetricDescriptor("93830-8", "Light sleep duration", "Light sleep minutes per day", "activity", "Activity"),
    )

    private data class WeekKey(val monday: LocalDate) : Comparable<WeekKey> {
        override fun compareTo(other: WeekKey): Int = monday.compareTo(other.monday)
        val startIso: String get() = "${monday.format(DateTimeFormatter.ISO_LOCAL_DATE)}T00:00:00Z"
        val endIso: String get() = "${monday.plusDays(6).format(DateTimeFormatter.ISO_LOCAL_DATE)}T23:59:59Z"
    }

    fun buildFhirBundleJson(
        samples: WearableSampleSet,
        patientId: String = "example-patient",
        deviceDisplay: String = "Android Health Connect",
        defaultZone: ZoneOffset = ZoneOffset.UTC,
    ): ByteArray {
        val entries = ArrayList<Map<String, Any?>>()

        fun addObservation(loincCode: String, week: WeekKey, rawMean: Double, sampleCount: Int) {
            val spec = FhirParser.WEARABLE_METRICS[loincCode] ?: return
            val desc = descriptors[loincCode] ?: return
            if (!rawMean.isFinite() || rawMean < spec.min || rawMean > spec.max) return
            val rounded = roundOneDecimal(rawMean)
            if (rounded < spec.min || rounded > spec.max) return
            val id = "hc-$loincCode-${week.monday.format(DateTimeFormatter.ISO_LOCAL_DATE)}"
            val obs = linkedMapOf<String, Any?>(
                "resourceType" to "Observation",
                "id" to id,
                "status" to "final",
                "category" to listOf(
                    mapOf(
                        "coding" to listOf(
                            mapOf(
                                "system" to FhirParser.OBSERVATION_CATEGORY,
                                "code" to desc.categoryCode,
                                "display" to desc.categoryDisplay,
                            ),
                        ),
                    ),
                ),
                "code" to mapOf(
                    "coding" to listOf(
                        mapOf(
                            "system" to FhirParser.LOINC,
                            "code" to desc.loincCode,
                            "display" to desc.display,
                        ),
                    ),
                    "text" to desc.text,
                ),
                "subject" to mapOf("reference" to "Patient/$patientId"),
                "effectivePeriod" to mapOf(
                    "start" to week.startIso,
                    "end" to week.endIso,
                ),
                "valueQuantity" to mapOf(
                    "value" to rounded,
                    "unit" to spec.unit,
                    "system" to FhirParser.UCUM,
                    "code" to spec.unit,
                ),
                "device" to mapOf("display" to deviceDisplay),
                "note" to listOf(
                    mapOf("text" to "Weekly mean from $sampleCount Health Connect records"),
                ),
            )
            entries.add(
                mapOf(
                    "fullUrl" to "urn:uuid:Observation-$id",
                    "resource" to obs,
                ),
            )
        }

        // Instantaneous point metrics: simple arithmetic mean per ISO week.
        emitInstantaneousMeans("40443-4", samples.restingHeartRateBpm, defaultZone, ::addObservation)
        emitInstantaneousMeans("80404-7", samples.hrvRmssdMs, defaultZone, ::addObservation)
        emitInstantaneousMeans("29463-7", samples.bodyWeightKg, defaultZone, ::addObservation)
        emitInstantaneousMeans("94122-9", samples.vo2Max, defaultZone, ::addObservation)
        emitInstantaneousMeans("9279-1", samples.respiratoryRate, defaultZone, ::addObservation)
        emitInstantaneousMeans("59408-5", samples.oxygenSaturationPct, defaultZone, ::addObservation)
        emitInstantaneousMeans("41982-0", samples.bodyFatPct, defaultZone, ::addObservation)

        // Daily-summed activity totals: sum per day, then average across observed active days in that week.
        emitDailyTotalWeeklyMeans("41950-7", samples.steps, defaultZone, ::addObservation)
        emitDailyTotalWeeklyMeans("55411-3", samples.exerciseMinutes, defaultZone, ::addObservation)
        emitDailyTotalWeeklyMeans("41981-2", samples.activeCaloriesKcal, defaultZone, ::addObservation)

        // Sleep sessions: group by wake-up local date, compute daily sums for total/deep/REM/light,
        // then average over nights recorded in each ISO week.
        emitSleepWeeklyMeans(samples.sleepSessions, defaultZone, ::addObservation)

        val bundle = linkedMapOf<String, Any?>(
            "resourceType" to "Bundle",
            "type" to "collection",
            "identifier" to mapOf(
                "system" to "urn:klarbefund:wearables",
                "value" to "android-health-connect-weekly",
            ),
            "entry" to entries,
        )
        return JsonHelpers.toJsonString(bundle).toByteArray(Charsets.UTF_8)
    }

    private fun emitInstantaneousMeans(
        loincCode: String,
        samples: List<TimedValueSample>,
        defaultZone: ZoneOffset,
        emit: (String, WeekKey, Double, Int) -> Unit,
    ) {
        if (samples.isEmpty()) return
        val grouped = samples.groupBy { weekOf(it.timestamp, it.zoneOffset ?: defaultZone) }
        for (week in grouped.keys.sorted()) {
            val items = grouped[week].orEmpty()
            val mean = items.map { it.value }.average()
            emit(loincCode, week, mean, items.size)
        }
    }

    private fun emitDailyTotalWeeklyMeans(
        loincCode: String,
        samples: List<IntervalValueSample>,
        defaultZone: ZoneOffset,
        emit: (String, WeekKey, Double, Int) -> Unit,
    ) {
        if (samples.isEmpty()) return
        val byDay = HashMap<LocalDate, Pair<Double, Int>>()
        for (s in samples) {
            val day = s.start.atOffset(s.zoneOffset ?: defaultZone).toLocalDate()
            val prev = byDay[day] ?: (0.0 to 0)
            byDay[day] = (prev.first + s.value) to (prev.second + 1)
        }
        val byWeek = byDay.entries.groupBy { WeekKey(it.key.with(TemporalAdjusters.previousOrSame(DayOfWeek.MONDAY))) }
        for (week in byWeek.keys.sorted()) {
            val days = byWeek[week].orEmpty()
            val dailyMean = days.sumOf { it.value.first } / days.size.toDouble()
            val count = days.sumOf { it.value.second }
            emit(loincCode, week, dailyMean, count)
        }
    }

    private fun emitSleepWeeklyMeans(
        sessions: List<SleepIntervalSample>,
        defaultZone: ZoneOffset,
        emit: (String, WeekKey, Double, Int) -> Unit,
    ) {
        if (sessions.isEmpty()) return
        data class DaySleep(var totalHours: Double = 0.0, var deepMin: Double = 0.0, var remMin: Double = 0.0, var lightMin: Double = 0.0, var count: Int = 0)
        val byNight = HashMap<LocalDate, DaySleep>()
        for (s in sessions) {
            if (s.totalMinutes <= 0.0) continue
            val wakeDay = s.end.atOffset(s.zoneOffset ?: defaultZone).toLocalDate()
            val acc = byNight.getOrPut(wakeDay) { DaySleep() }
            acc.totalHours += s.totalMinutes / 60.0
            acc.deepMin += s.deepMinutes
            acc.remMin += s.remMinutes
            acc.lightMin += s.lightMinutes
            acc.count += 1
        }
        val byWeek = byNight.entries.groupBy { WeekKey(it.key.with(TemporalAdjusters.previousOrSame(DayOfWeek.MONDAY))) }
        for (week in byWeek.keys.sorted()) {
            val nights = byWeek[week].orEmpty()
            val n = nights.size.toDouble()
            val count = nights.sumOf { it.value.count }
            emit("93832-4", week, nights.sumOf { it.value.totalHours } / n, count)
            val deepSum = nights.sumOf { it.value.deepMin }
            if (deepSum > 0.0) emit("93831-6", week, deepSum / n, count)
            val remSum = nights.sumOf { it.value.remMin }
            if (remSum > 0.0) emit("93829-0", week, remSum / n, count)
            val lightSum = nights.sumOf { it.value.lightMin }
            if (lightSum > 0.0) emit("93830-8", week, lightSum / n, count)
        }
    }

    private fun weekOf(instant: Instant, zoneOffset: ZoneOffset): WeekKey {
        val date = instant.atOffset(zoneOffset).toLocalDate()
        return WeekKey(date.with(TemporalAdjusters.previousOrSame(DayOfWeek.MONDAY)))
    }

    private fun roundOneDecimal(value: Double): Double = (value * 10.0).roundToLong() / 10.0
}
