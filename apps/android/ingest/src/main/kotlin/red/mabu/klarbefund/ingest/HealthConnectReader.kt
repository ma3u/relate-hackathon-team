package red.mabu.klarbefund.ingest

import android.content.Context
import androidx.health.connect.client.HealthConnectClient
import androidx.health.connect.client.PermissionController
import androidx.health.connect.client.permission.HealthPermission
import androidx.health.connect.client.records.ActiveCaloriesBurnedRecord
import androidx.health.connect.client.records.BodyFatRecord
import androidx.health.connect.client.records.ExerciseSessionRecord
import androidx.health.connect.client.records.HeartRateVariabilityRmssdRecord
import androidx.health.connect.client.records.OxygenSaturationRecord
import androidx.health.connect.client.records.Record
import androidx.health.connect.client.records.RespiratoryRateRecord
import androidx.health.connect.client.records.RestingHeartRateRecord
import androidx.health.connect.client.records.SleepSessionRecord
import androidx.health.connect.client.records.StepsRecord
import androidx.health.connect.client.records.Vo2MaxRecord
import androidx.health.connect.client.records.WeightRecord
import androidx.health.connect.client.request.ReadRecordsRequest
import androidx.health.connect.client.time.TimeRangeFilter
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.time.Duration
import java.time.Instant
import java.time.ZoneOffset
import java.time.temporal.ChronoUnit
import kotlin.reflect.KClass

enum class HealthConnectAvailability {
    AVAILABLE,
    PROVIDER_UPDATE_REQUIRED,
    UNAVAILABLE,
}

data class HealthConnectStatus(
    val availability: HealthConnectAvailability,
    val grantedCount: Int,
    val totalPermissions: Int,
) {
    val hasAnyReadPermission: Boolean get() = grantedCount > 0
    val hasAllReadPermissions: Boolean get() = grantedCount >= totalPermissions
}

data class HealthConnectReadOutput(
    val sampleSet: WearableSampleSet,
    val grantedPermissions: Set<String>,
    val bundleJson: ByteArray,
)

/**
 * Read-only Android Health Connect adapter polling the 11 wearable record types
 * mapped onto Klarbefund's 14 `WEARABLE_METRICS` LOINCs.
 */
object HealthConnectReader {
    val READ_PERMISSIONS: Set<String> = setOf(
        HealthPermission.getReadPermission(RestingHeartRateRecord::class),
        HealthPermission.getReadPermission(HeartRateVariabilityRmssdRecord::class),
        HealthPermission.getReadPermission(StepsRecord::class),
        HealthPermission.getReadPermission(WeightRecord::class),
        HealthPermission.getReadPermission(ExerciseSessionRecord::class),
        HealthPermission.getReadPermission(Vo2MaxRecord::class),
        HealthPermission.getReadPermission(RespiratoryRateRecord::class),
        HealthPermission.getReadPermission(OxygenSaturationRecord::class),
        HealthPermission.getReadPermission(ActiveCaloriesBurnedRecord::class),
        HealthPermission.getReadPermission(BodyFatRecord::class),
        HealthPermission.getReadPermission(SleepSessionRecord::class),
    )

    fun permissionRequestContract() = PermissionController.createRequestPermissionResultContract()

    fun getAvailability(context: Context): HealthConnectAvailability =
        when (HealthConnectClient.getSdkStatus(context)) {
            HealthConnectClient.SDK_AVAILABLE -> HealthConnectAvailability.AVAILABLE
            HealthConnectClient.SDK_UNAVAILABLE_PROVIDER_UPDATE_REQUIRED ->
                HealthConnectAvailability.PROVIDER_UPDATE_REQUIRED
            else -> HealthConnectAvailability.UNAVAILABLE
        }

    suspend fun getStatus(context: Context): HealthConnectStatus = withContext(Dispatchers.IO) {
        val availability = getAvailability(context)
        if (availability != HealthConnectAvailability.AVAILABLE) {
            return@withContext HealthConnectStatus(availability, 0, READ_PERMISSIONS.size)
        }
        val granted = try {
            HealthConnectClient.getOrCreate(context).permissionController.getGrantedPermissions()
        } catch (_: Exception) {
            emptySet()
        }
        val matching = granted.count { it in READ_PERMISSIONS }
        HealthConnectStatus(availability, matching, READ_PERMISSIONS.size)
    }

    suspend fun readWeeklyWearables(
        context: Context,
        weeks: Int = 12,
        patientId: String = "example-patient",
        now: Instant = Instant.now(),
    ): HealthConnectReadOutput = withContext(Dispatchers.IO) {
        val availability = getAvailability(context)
        require(availability == HealthConnectAvailability.AVAILABLE) {
            "Health Connect is not available on this device ($availability)."
        }

        val client = HealthConnectClient.getOrCreate(context)
        val granted = client.permissionController.getGrantedPermissions()
        val end = now
        val start = now.minus((weeks.coerceIn(1, 52) * 7L), ChronoUnit.DAYS)
        val filter = TimeRangeFilter.between(start, end)

        suspend fun <T : Record> readIfGranted(klass: KClass<T>): List<T> {
            val perm = HealthPermission.getReadPermission(klass)
            if (perm !in granted) return emptyList()
            val all = ArrayList<T>()
            var pageToken: String? = null
            do {
                val resp = client.readRecords(
                    ReadRecordsRequest(
                        recordType = klass,
                        timeRangeFilter = filter,
                        pageSize = 1000,
                        pageToken = pageToken,
                    ),
                )
                all += resp.records
                pageToken = resp.pageToken
            } while (!pageToken.isNullOrEmpty())
            return all
        }

        val restingHr = readIfGranted(RestingHeartRateRecord::class).map {
            TimedValueSample(it.time, it.beatsPerMinute.toDouble(), it.zoneOffset)
        }
        val hrv = readIfGranted(HeartRateVariabilityRmssdRecord::class).map {
            TimedValueSample(it.time, it.heartRateVariabilityMillis, it.zoneOffset)
        }
        val steps = readIfGranted(StepsRecord::class).map {
            IntervalValueSample(it.startTime, it.endTime, it.count.toDouble(), it.startZoneOffset)
        }
        val weights = readIfGranted(WeightRecord::class).map {
            TimedValueSample(it.time, it.weight.inKilograms, it.zoneOffset)
        }
        val exercise = readIfGranted(ExerciseSessionRecord::class).mapNotNull { rec ->
            val mins = Duration.between(rec.startTime, rec.endTime).toMinutes().toDouble()
            if (mins > 0.0) IntervalValueSample(rec.startTime, rec.endTime, mins, rec.startZoneOffset) else null
        }
        val vo2 = readIfGranted(Vo2MaxRecord::class).map {
            TimedValueSample(it.time, it.vo2MillilitersPerMinuteKilogram, it.zoneOffset)
        }
        val respRate = readIfGranted(RespiratoryRateRecord::class).map {
            TimedValueSample(it.time, it.rate, it.zoneOffset)
        }
        val spo2 = readIfGranted(OxygenSaturationRecord::class).map {
            TimedValueSample(it.time, it.percentage.value, it.zoneOffset)
        }
        val calories = readIfGranted(ActiveCaloriesBurnedRecord::class).map {
            IntervalValueSample(it.startTime, it.endTime, it.energy.inKilocalories, it.startZoneOffset)
        }
        val bodyFat = readIfGranted(BodyFatRecord::class).map {
            TimedValueSample(it.time, it.percentage.value, it.zoneOffset)
        }
        val sleep = readIfGranted(SleepSessionRecord::class).map { rec ->
            var deepMin = 0.0
            var remMin = 0.0
            var lightMin = 0.0
            for (stage in rec.stages) {
                val mins = Duration.between(stage.startTime, stage.endTime).toMinutes().toDouble()
                if (mins <= 0.0) continue
                when (stage.stage) {
                    SleepSessionRecord.STAGE_TYPE_DEEP -> deepMin += mins
                    SleepSessionRecord.STAGE_TYPE_REM -> remMin += mins
                    SleepSessionRecord.STAGE_TYPE_LIGHT,
                    SleepSessionRecord.STAGE_TYPE_SLEEPING -> lightMin += mins
                }
            }
            val totalMin = Duration.between(rec.startTime, rec.endTime).toMinutes().toDouble()
            SleepIntervalSample(
                start = rec.startTime,
                end = rec.endTime,
                totalMinutes = totalMin,
                deepMinutes = deepMin,
                remMinutes = remMin,
                lightMinutes = lightMin,
                zoneOffset = rec.startZoneOffset,
            )
        }

        val sampleSet = WearableSampleSet(
            restingHeartRateBpm = restingHr,
            hrvRmssdMs = hrv,
            steps = steps,
            bodyWeightKg = weights,
            exerciseMinutes = exercise,
            vo2Max = vo2,
            respiratoryRate = respRate,
            oxygenSaturationPct = spo2,
            activeCaloriesKcal = calories,
            bodyFatPct = bodyFat,
            sleepSessions = sleep,
        )
        val bundleJson = WearableWeeklyAggregator.buildFhirBundleJson(
            samples = sampleSet,
            patientId = patientId,
            defaultZone = ZoneOffset.UTC,
        )
        HealthConnectReadOutput(
            sampleSet = sampleSet,
            grantedPermissions = granted.filter { it in READ_PERMISSIONS }.toSet(),
            bundleJson = bundleJson,
        )
    }
}
