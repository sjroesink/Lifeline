package ink.roes.lifeline

import androidx.room.Room
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class CheckInTest {
    @Test
    fun openClosedAndPointCheckInsUseLocalDaysAndPreserveOriginalPayloads() = runBlocking {
        val app = InstrumentationRegistry.getInstrumentation().targetContext
        val db = Room.inMemoryDatabaseBuilder(app, JournalDatabase::class.java).build()
        try {
            val queue = db.queue()
            val types = Favorites(app).types().associateBy { it.key }
            val zone = ZoneId.of("Europe/Amsterdam")
            val day = LocalDate.of(2024, 10, 27)
            val boundary = day.atStartOfDay(zone).toInstant()
            val next = day.plusDays(1).atStartOfDay(zone).toInstant()
            assertEquals(25 * 3600L, next.epochSecond - boundary.epochSecond)
            val at = boundary.minusSeconds(300)
            val headache = types.getValue("headache")
            val severity = headache.fields.single { it.key == "severity" }.options!!.first()
            val tracked = newCheckIn(headache, severity, at, null, zone)
            queue.insert(tracked)
            val single = tracked.copy(id = "older-point", episodeUntilMs = null)
            queue.insert(single)
            val energy = newCheckIn(types.getValue("energy"), "3", at, boundary, zone)
            queue.insert(energy)
            val mood = newCheckIn(types.getValue("mood"), "4", boundary, null, zone)
            queue.insert(mood)
            suspend fun ids(start: Instant, end: Instant) =
                queue.checkIns(start.toEpochMilli(), end.toEpochMilli()).first().map { it.id }.toSet()
            assertEquals(setOf(tracked.id, single.id, energy.id), ids(at.minusSeconds(600), boundary))
            assertEquals(setOf(tracked.id, mood.id), ids(boundary, next))
            val end = boundary.plusSeconds(900)
            val values = JSONObject(tracked.valuesJson).put("end", end.toString()).toString()
            assertEquals(1, queue.correct(tracked.id, 1, at.toString(), values))
            val saved = requireNotNull(queue.byId(tracked.id))
            assertEquals(tracked.recordedAt, saved.recordedAt)
            assertEquals(tracked.valuesJson, saved.valuesJson)
            assertEquals(end.toEpochMilli(), saved.episodeUntilMs)
            assertEquals(setOf(tracked.id, mood.id), ids(boundary, next))
            assertTrue(ids(next, next.plusSeconds(86400)).isEmpty())
            assertEquals(0, queue.correct(energy.id, 1, next.toString(), energy.valuesJson))
            queue.finish(tracked.id, "sent")
            queue.finishCorrection(tracked.id, 1, at.toString(), values, "sent", 2)
            assertEquals(1, queue.correct(tracked.id, 2, at.toString(), tracked.valuesJson))
            assertEquals(OPEN_EPISODE, queue.byId(tracked.id)?.episodeUntilMs)
        } finally { db.close() }
    }

    @Test
    fun deletingUnsyncedEntriesErasesLocallyAndDeletingSyncedEntriesQueuesServerErasure() = runBlocking {
        val app = InstrumentationRegistry.getInstrumentation().targetContext
        val db = Room.inMemoryDatabaseBuilder(app, JournalDatabase::class.java).build()
        try {
            val queue = db.queue()
            val types = Favorites(app).types().associateBy { it.key }
            val zone = ZoneId.of("Europe/Amsterdam")
            val now = Instant.parse("2026-12-04T12:00:00Z")

            val local = newCheckIn(types.getValue("mood"), "4", now, null, zone)
            val synced = newCheckIn(types.getValue("energy"), "3", now, null, zone)
            queue.insert(local)
            queue.insert(synced)
            assertEquals(2, queue.count().first())

            // Unsynced entries are erased locally right away.
            assertEquals(1, queue.requestDelete(local.id, 1))
            assertNull(queue.byId(local.id))
            assertEquals(1, queue.count().first())

            // Synced entries transition to delete_pending until acknowledged by the server.
            queue.finish(synced.id, "sent")
            assertEquals(0, queue.count().first())
            assertEquals(0, queue.requestDelete(synced.id, 2)) // Stale version rejected.
            assertEquals(1, queue.requestDelete(synced.id, 1))
            assertEquals(1, queue.count().first())
            assertEquals(listOf(synced.id), queue.deletions().map { it.id })
            assertTrue(queue.checkIns(now.minusSeconds(3600).toEpochMilli(), now.plusSeconds(3600).toEpochMilli()).first().isEmpty())

            // Conflict surfaces cleanly and stays removable after server resolution.
            queue.finishDeleteConflict(synced.id, 1)
            assertEquals("delete_conflict", queue.byId(synced.id)?.correctionState)
            assertEquals(0, queue.count().first())

            // Re-queuing and acknowledging removes the row completely.
            assertEquals(1, queue.requestDelete(synced.id, 1))
            queue.erase(synced.id)
            assertNull(queue.byId(synced.id))
        } finally { db.close() }
    }
}
