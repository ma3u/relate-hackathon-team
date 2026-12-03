package red.mabu.klarbefund

import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import red.mabu.klarbefund.relate.RelateDatabase
import red.mabu.klarbefund.relate.RelateException
import java.io.File

@RunWith(AndroidJUnit4::class)
class RelateNativeInstrumentedTest {
    @Test
    fun nativeRelateAbiOpenQueryCommitRollbackAndReopenWork() {
        assertEquals(2, RelateDatabase.abiVersion())

        val ctx = InstrumentationRegistry.getInstrumentation().targetContext
        val dir = File(ctx.cacheDir, "relate-step6-test").apply {
            deleteRecursively()
            mkdirs()
        }
        val dbPath = File(dir, "health.rl").absolutePath

        RelateDatabase.open(dbPath).use { db ->
            db.connect().use { conn ->
                conn.execute("CREATE CONSTRAINT patient_id IF NOT EXISTS FOR (n:Patient) REQUIRE n.id IS UNIQUE")
                conn.execute("CREATE CONSTRAINT obs_id IF NOT EXISTS FOR (n:Observation) REQUIRE n.resourceId IS UNIQUE")

                conn.begin()
                conn.execute(
                    "MERGE (p:Patient {id: \$id}) SET p.birthYear = \$yr, p.gender = \$sex",
                    mapOf("id" to "p-synthetic", "yr" to 1978, "sex" to "male")
                )
                val bookmark1 = conn.commit()
                assertNotNull(bookmark1)
                assertTrue(bookmark1!!.startsWith("relate:"))

                val obsCount = conn.transaction { tx ->
                    tx.execute(
                        "UNWIND \$rows AS r " +
                            "MATCH (p:Patient {id: \$pid}) " +
                            "MERGE (o:Observation {resourceId: r.rid}) " +
                            "SET o.code = r.code, o.valueQuantity = r.val, o.unit = r.unit, o.ok = r.ok " +
                            "MERGE (p)-[:HAS_OBSERVATION]->(o)",
                        mapOf(
                            "pid" to "p-synthetic",
                            "rows" to listOf(
                                mapOf("rid" to "obs-1", "code" to "2089-1", "val" to 132.5, "unit" to "mg/dL", "ok" to true),
                                mapOf("rid" to "obs-2", "code" to "4548-4", "val" to 5.4, "unit" to "%", "ok" to true),
                            )
                        )
                    )
                    tx.query("MATCH (o:Observation) RETURN count(o) AS n").single()["n"] as Long
                }
                assertEquals(2L, obsCount)

                // Verify rollback leaves graph unchanged
                conn.begin()
                conn.execute("CREATE (tmp:Patient {id: 'rollback-only'})")
                conn.rollback()

                val count = conn.query("MATCH (p:Patient) RETURN count(p) AS n").single()["n"] as Long
                assertEquals(1L, count)
            }
            db.checkpoint()
        }

        // Reopen strictly read-only and verify persistence + write refusal
        RelateDatabase.openReadOnly(dbPath).use { roDb ->
            roDb.connect().use { roConn ->
                val obs = roConn.query(
                    "MATCH (:Patient {id: \$pid})-[:HAS_OBSERVATION]->(o:Observation) " +
                        "RETURN o.resourceId AS rid, o.valueQuantity AS val, o.ok AS ok ORDER BY rid",
                    mapOf("pid" to "p-synthetic")
                )
                assertEquals(2, obs.size)
                assertEquals("obs-1", obs[0]["rid"])
                assertEquals(132.5, obs[0]["val"] as Double, 0.001)
                assertEquals(true, obs[0]["ok"])

                var threwReadOnly = false
                try {
                    roConn.execute("CREATE (n:Patient {id: 'blocked'})")
                } catch (_: RelateException) {
                    threwReadOnly = true
                }
                assertTrue(threwReadOnly)
            }
        }

        dir.deleteRecursively()
    }
}
