package ink.roes.lifeline

import androidx.room.Room
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class TravelModeTest {
    @Test
    fun successiveSpeedsSuggestModesAndUncertainOrMissingEvidenceBreaksTrips() {
        fun fix(i: Int, longitude: Double, error: Float? = 1f, gap: Boolean = false) =
            MapFix(0.0, longitude, gap, i * 30000L, i * 30000000000L, error, 30, "p$i", null)
        val points = listOf(fix(0, .0), fix(1, .0004), fix(2, .0016), fix(3, .0076), fix(4, .0136),
            fix(5, .020, gap = true), fix(6, .026), fix(7, .0266, error = 12f), fix(8, .035, error = null))
        val trips = deriveTrips(points, 0, 300000)
        assertEquals(listOf(TravelMode.WALK, TravelMode.CYCLE, TravelMode.VEHICLE, TravelMode.VEHICLE,
            TravelMode.UNKNOWN), trips.map { it.mode })
        assertEquals(listOf(1, 1, 2, 1, 1), trips.map { it.edges.size })
        val clipped = deriveTrips(points, 100000, 110000).single()
        assertEquals(100000L, clipped.start)
        assertEquals(110000L, clipped.end)
        assertEquals(90000L, clipped.edges.single().start)
    }

    @Test
    fun correctedTransferPersistsAcrossInferenceAndAnErasedBridgeCannotBeEditedOrRecreated() = runBlocking {
        val app = InstrumentationRegistry.getInstrumentation().targetContext
        val db = Room.inMemoryDatabaseBuilder(app, JournalDatabase::class.java).build()
        try {
            val routes = db.routes()
            routes.begin(RouteSession("ride", 1, 0, "UTC", profile = "MOVING", intervalSeconds = 30))
            for (i in 0..3) {
                val ms = 1000 + i * 30000L
                routes.record(RoutePoint("p$i", "ride", ms, ms, ms * 1000000, 0.0, .005 * i,
                    2f, "test", true, "MOVING", 30, false, "UTC", true))
            }
            suspend fun trips() = deriveTrips(routes.routeSnapshot(0, 100000), 0, 100000)
            val original = trips().single()
            assertEquals(TravelMode.VEHICLE, original.mode)
            assertTrue(correctTrip(db, original, 0, 100000, TravelMode.TRAIN, 1..2))
            assertFalse(correctTrip(db, original, 0, 100000, TravelMode.CAR))
            val corrected = trips().last()
            assertTrue(corrected.manual)
            assertEquals(listOf(TravelMode.VEHICLE, TravelMode.TRAIN), trips().map { it.mode })
            assertTrue(correctTrip(db, corrected, 0, 100000, null))
            assertEquals(original, trips().single())
            assertTrue(correctTrip(db, original, 0, 100000, TravelMode.TRAIN))
            val train = trips().single()
            routes.exclude(RouteExclusion("between-fixes", 40000, 50000))
            assertFalse(correctTrip(db, train, 0, 100000, TravelMode.CAR))
            val split = trips()
            assertEquals(2, split.size)
            assertTrue(split.all { it.mode == TravelMode.TRAIN && it.manual })
            db.openHelper.readableDatabase.query("SELECT count(*) FROM travel_corrections").use {
                assertTrue(it.moveToFirst()); assertEquals(2, it.getInt(0))
            }
            routes.end("ride", 91000, "paused")
            routes.eraseFinished()
            db.openHelper.readableDatabase.query("SELECT count(*) FROM travel_corrections").use {
                assertTrue(it.moveToFirst()); assertEquals(0, it.getInt(0))
            }
        } finally { db.close() }
    }
}
