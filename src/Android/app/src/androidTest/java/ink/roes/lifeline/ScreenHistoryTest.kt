package ink.roes.lifeline

import androidx.room.Room
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class ScreenHistoryTest {
    private val cursor = ScreenCursor(session = "test", nextMs = 100, clockMs = 100, elapsedMs = 50,
        boot = 1, anchorMs = 100, interactive = true)

    @Test fun halfOpenQueriesRetainTheLastEdgeAcrossReads() {
        val (next, first) = screenPeriods(cursor, listOf(ScreenChange(80, false), ScreenChange(120, false),
            ScreenChange(180, true)), 180, 190, 140)
        assertEquals(listOf(Triple(100L, 120L, true)), first.map { Triple(it.startMs, it.endMs, it.interactive) })
        val (_, second) = screenPeriods(next, listOf(ScreenChange(180, true)), 200, 210, 160)
        assertEquals(listOf(Triple(120L, 180L, false)), second.map { Triple(it.startMs, it.endMs, it.interactive) })
    }

    @Test fun contradictoryMissingAndRestartEventsLeaveGaps() {
        val (_, rows) = screenPeriods(cursor, listOf(ScreenChange(110, true), ScreenChange(120, null),
            ScreenChange(125, false), ScreenChange(125, true), ScreenChange(130, false),
            ScreenChange(140, true)), 150, 155, 105)
        assertEquals(listOf(130L to 140L), rows.map { it.startMs to it.endMs })
        assertFalse(rows.single().interactive)
        assertTrue(screenPeriods(cursor, emptyList(), 150, 155, 105).second.isEmpty())
        assertTrue(screenPeriods(cursor, listOf(ScreenChange(200 + SCREEN_HORIZON_MS, false)),
            300 + SCREEN_HORIZON_MS, 310 + SCREEN_HORIZON_MS, 260 + SCREEN_HORIZON_MS).second.isEmpty())
    }

    @Test fun rebootTimeChangesAndLongAbsencesBreakContinuity() {
        assertTrue(screenContinuous(cursor, 600, 550, 1))
        assertFalse(screenContinuous(cursor, 90, 60, 1))
        assertFalse(screenContinuous(cursor, 20_600, 550, 1))
        assertFalse(screenContinuous(cursor, 600, 550, 2))
        assertFalse(screenContinuous(cursor, 100 + SCREEN_HORIZON_MS + 1, 51 + SCREEN_HORIZON_MS, 1))
    }

    @Test fun replayPauseAndErasureInvalidateOutstandingReads() = runBlocking {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val db = Room.inMemoryDatabaseBuilder(context, JournalDatabase::class.java).build()
        try {
            val history = db.screens()
            val (next, rows) = screenPeriods(cursor, listOf(ScreenChange(120, false)), 150, 155, 105)
            history.checkpoint(cursor)
            history.advance(cursor, next, rows)
            history.advance(cursor, next, rows)
            assertEquals(rows, history.recent().first())
            history.clear()
            history.advance(cursor, next, rows)
            assertTrue(history.recent().first().isEmpty())
            assertNull(history.cursor())
            history.checkpoint(cursor.copy(session = "new"))
            history.stopSession(cursor.session)
            assertEquals("new", history.cursor()?.session)
        } finally { db.close() }
    }
}
