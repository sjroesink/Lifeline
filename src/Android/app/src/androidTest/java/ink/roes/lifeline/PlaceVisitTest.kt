package ink.roes.lifeline

import androidx.room.Room
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import java.time.LocalDate
import java.time.ZoneId
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class PlaceVisitTest {
    private val marker = NamedPlace("marker", "Test marker", 0.0, 0.0, 100)
    private fun fix(ms: Long, longitude: Double = 0.0, accuracy: Float? = 4f, gap: Boolean = false) =
        MapFix(0.0, longitude, gap, ms, ms * 1_000_000, accuracy, 60, "fix-$ms", null)

    @Test
    fun midnightSplitsDwellTimeAndPreservesOnlyObservedTransitionWindows() {
        val date = LocalDate.of(2026, 10, 25)
        val zone = ZoneId.of("Europe/Amsterdam")
        val from = date.atStartOfDay(zone).toInstant().toEpochMilli()
        val end = date.plusDays(1).atStartOfDay(zone).toInstant().toEpochMilli()
        assertEquals(25 * 3600000L, end - from)
        val fixes = listOf(fix(from - 90000, .01), fix(from - 60000), fix(from + 60000), fix(from + 120000, .01))
        val previous = deriveVisits(fixes, listOf(marker), from - 86400000L, from).visits.single()
        val next = deriveVisits(fixes, listOf(marker), from, end).visits.single()
        assertEquals(60000L, previous.last - previous.first)
        assertEquals(60000L, next.last - next.first)
        assertEquals(from - 90000, previous.arrivalAfter)
        assertNull(previous.departureBy)
        assertNull(next.arrivalAfter)
        assertEquals(from + 120000, next.departureBy)
    }

    @Test
    fun uncertaintyGapsAndClockJumpsNeverBecomeDwellTime() {
        val fixes = listOf(fix(1000), fix(2000, accuracy = null), fix(3000), fix(4000, gap = true),
            fix(5000, .00086, accuracy = 25f), fix(6000), fix(900000), fix(800000).copy(elapsedNanos = 901000000000))
        val day = deriveVisits(fixes, listOf(marker), 0, 1000000)
        assertEquals(2, day.uncertainFixes)
        assertEquals(6, day.visits.size)
        assertTrue(day.visits.all { it.first == it.last && it.arrivalAfter == null && it.departureBy == null })
        val overlap = deriveVisits(fixes, listOf(marker, marker.copy(id = "overlap")), 0, 1000000)
        assertTrue(overlap.visits.isEmpty())
    }

    @Test
    fun editingTheRadiusAndErasingAPeriodRecomputeHistoricalVisitsFromRetainedPoints() = runBlocking {
        val app = InstrumentationRegistry.getInstrumentation().targetContext
        val db = Room.inMemoryDatabaseBuilder(app, JournalDatabase::class.java).build()
        try {
            val routes = db.routes()
            routes.begin(RouteSession("walk", 1, 0, "UTC", profile = "MOVING", intervalSeconds = 60))
            val longitudes = listOf(-.004, -.0004, 0.0, .0004, .004)
            for ((i, longitude) in longitudes.withIndex()) {
                val ms = (i + 1) * 60000L
                routes.record(RoutePoint("fix-$i", "walk", ms, ms, ms * 1000000, 0.0, longitude,
                    4f, "test", true, "MOVING", 60, false, "UTC", true))
            }
            routes.savePlace(marker)
            suspend fun visits() = deriveVisits(routes.mapFixes(0, 360000).first(), routes.places().first(), 0, 360000).visits
            assertEquals(120000L, visits().single().let { it.last - it.first })
            routes.savePlace(marker.copy(radiusMeters = 20))
            assertEquals(180000L, visits().single().first)
            routes.savePlace(marker)
            routes.exclude(RouteExclusion("erased", 160000, 190000))
            val split = visits()
            assertEquals(2, split.size)
            assertNull(split.first().departureBy)
            assertNull(split.last().arrivalAfter)
            routes.deletePlace(marker.id)
            assertTrue(visits().isEmpty())
            assertEquals(4, routes.mapFixes(0, 360000).first().size)
        } finally { db.close() }
    }
}
