package ink.roes.lifeline

import androidx.room.*
import kotlinx.coroutines.flow.Flow
import java.util.UUID
import kotlin.math.abs

internal const val SCREEN_HORIZON_MS = 24 * 60 * 60 * 1000L

@Entity(tableName = "screen_cursor")
data class ScreenCursor(@PrimaryKey val id: Int = 1, val session: String, val nextMs: Long,
    val clockMs: Long, val elapsedMs: Long, val boot: Int, val anchorMs: Long?, val interactive: Boolean?)

@Entity(tableName = "screen_intervals", indices = [Index("endMs")])
data class ScreenInterval(@PrimaryKey val id: String, val startMs: Long, val endMs: Long, val interactive: Boolean,
    val deliveredTo: String = "", @ColumnInfo(defaultValue = "0") val rejected: Boolean = false)

@Dao
interface ScreenHistory {
    @Query("SELECT * FROM screen_cursor WHERE id=1") suspend fun cursor(): ScreenCursor?
    @Query("SELECT * FROM screen_cursor WHERE id=1") fun status(): Flow<ScreenCursor?>
    @Upsert suspend fun checkpoint(cursor: ScreenCursor)
    @Query("DELETE FROM screen_cursor WHERE id=1") suspend fun stop()
    @Query("DELETE FROM screen_cursor WHERE session=:session") suspend fun stopSession(session: String)
    @Insert suspend fun insert(rows: List<ScreenInterval>)
    @Query("SELECT * FROM screen_intervals ORDER BY endMs DESC LIMIT 5") fun recent(): Flow<List<ScreenInterval>>
    @Query("DELETE FROM screen_intervals") suspend fun erase()
    @Query("SELECT * FROM screen_intervals WHERE deliveredTo<>:grant ORDER BY startMs,id LIMIT 128")
    suspend fun pending(grant: String): List<ScreenInterval>
    @Query("SELECT count(*) FROM screen_intervals WHERE deliveredTo<>:grant")
    fun pendingCount(grant: String): Flow<Int>
    @Query("SELECT count(*) FROM screen_intervals WHERE deliveredTo=:grant AND rejected")
    fun rejectedCount(grant: String): Flow<Int>
    @Query("UPDATE screen_intervals SET deliveredTo=:grant,rejected=:rejected WHERE id IN (:ids)")
    suspend fun acknowledge(ids: List<String>, grant: String, rejected: Boolean)

    @Transaction suspend fun advance(expected: ScreenCursor, next: ScreenCursor, intervals: List<ScreenInterval>) {
        if (cursor() != expected) return
        insert(intervals)
        checkpoint(next)
    }

    @Transaction suspend fun clear() { stop(); erase() }
}

internal data class ScreenChange(val time: Long, val interactive: Boolean?)

internal fun screenContinuous(cursor: ScreenCursor, now: Long, elapsed: Long, boot: Int): Boolean {
    val wallDelta = now - cursor.clockMs
    val elapsedDelta = elapsed - cursor.elapsedMs
    return boot == cursor.boot && elapsedDelta >= 0 && wallDelta in 0..SCREEN_HORIZON_MS && abs(wallDelta - elapsedDelta) <= 5000
}

internal fun screenPeriods(cursor: ScreenCursor, changes: List<ScreenChange>, until: Long, now: Long, elapsed: Long):
    Pair<ScreenCursor, List<ScreenInterval>> {
    var anchor = cursor.anchorMs
    var state = cursor.interactive
    val rows = mutableListOf<ScreenInterval>()
    for ((time, group) in changes.filter { it.time in cursor.nextMs until until }.groupBy { it.time }.toSortedMap()) {
        val next = group.map { it.interactive }.distinct().singleOrNull()
        val from = anchor
        // A restart, ambiguous edge or repeated state cannot close the preceding interval.
        if (from != null && state != null && next != null && next != state && time - from in 1..SCREEN_HORIZON_MS)
            rows.add(ScreenInterval(UUID.randomUUID().toString(), from, time, state))
        state = next
        anchor = if (next != null) time else null
    }
    return cursor.copy(nextMs = until, clockMs = now, elapsedMs = elapsed, anchorMs = anchor, interactive = state) to rows
}
