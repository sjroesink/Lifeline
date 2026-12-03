package ink.roes.lifeline

import android.location.Location
import androidx.room.Room
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class RouteHistoryTest {
    @Test
    fun batteryBoundariesChargingAndStationaryFixesSelectTheRequestedCadence() {
        val settings = RouteSettings()
        fun cadence(percent: Int?, charging: Boolean = false, saving: Boolean = false, still: Boolean = false) =
            settings.seconds(settings.profile(percent, charging, saving, still))
        assertEquals(30, cadence(31))
        assertEquals(120, cadence(30))
        assertEquals(120, cadence(15))
        assertEquals(900, cadence(14))
        assertEquals(30, cadence(14, charging = true))
        assertEquals(600, cadence(70, still = true))
        assertEquals(900, cadence(70, saving = true, still = true))
        assertEquals(120, cadence(null))
        assertFalse(settings.copy(lowBattery = 31).valid())
        val custom = settings.copy(moving = 10, balancedBattery = 40)
        assertEquals(10, custom.seconds(custom.profile(41, false, false, false)))
        assertEquals(RouteProfile.BALANCED, custom.profile(40, false, false, false))

        fun fix(seconds: Int, latitude: Double, accuracy: Float = 5f) = Location("test").also {
            it.latitude = latitude
            it.accuracy = accuracy
            it.elapsedRealtimeNanos = seconds * 1_000_000_000L
        }
        val motion = RouteMotion()
        motion.observe(fix(1, 0.0), false)
        motion.observe(fix(61, 0.00001), false)
        assertFalse(motion.still)
        motion.observe(fix(121, 0.00001), false)
        assertTrue(motion.still)
        motion.observe(fix(721, 0.01), false)
        assertFalse(motion.still)
        motion.observe(fix(1321, 0.01), true)
        assertFalse(motion.still)
        motion.observe(fix(1500, 0.01, 500f), false)
        assertFalse(motion.still)
    }

    @Test
    fun interruptedSessionsEndAtTheLastReceiptAndDeletingFinishedRoutesPreservesTheCurrentRun() = runBlocking {
        val app = InstrumentationRegistry.getInstrumentation().targetContext
        val db = Room.inMemoryDatabaseBuilder(app, JournalDatabase::class.java).build()
        try {
            val routes = db.routes()
            val old = RouteSession("old", 1, 1000, "UTC", profile = "MOVING", intervalSeconds = 30)
            routes.begin(old)
            routes.record(RoutePoint("sample", old.id, 2000, 2200, 123, 0.0, 0.0, 8f, "test", true, "MOVING", 30, true, "UTC", true))
            routes.begin(old.copy(id = "fresh", boot = 2))
            routes.recover("fresh", 2, true)
            val recovered = routes.recent().first().single { it.id == "old" }
            assertEquals(2200L, recovered.endedAt)
            assertEquals("reboot", recovered.endReason)
            assertEquals(1, recovered.gapCount)
            routes.eraseFinished()
            assertNull(routes.recent().first().single().endedAt)
            db.openHelper.readableDatabase.query("SELECT count(*) FROM route_points").use {
                assertTrue(it.moveToFirst())
                assertEquals(0, it.getInt(0))
            }
            routes.recover(null, 2, false)
            val revoked = routes.recent().first().single()
            assertEquals("permission", revoked.endReason)
            assertEquals(revoked.startedAt, revoked.endedAt)
        } finally { db.close() }
    }
}
