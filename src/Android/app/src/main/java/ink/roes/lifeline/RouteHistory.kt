package ink.roes.lifeline

import androidx.room.*
import androidx.sqlite.db.SupportSQLiteQuery
import kotlinx.coroutines.flow.Flow

@Entity(tableName = "route_sessions")
data class RouteSession(
    @PrimaryKey val id: String,
    val boot: Int,
    val startedAt: Long,
    val zone: String,
    val endedAt: Long? = null,
    val endReason: String? = null,
    val profile: String,
    val intervalSeconds: Int,
    val pointCount: Int = 0,
    val gapCount: Int = 0,
    val lastReceived: Long? = null,
)

@Entity(tableName = "route_points",
    foreignKeys = [ForeignKey(entity = RouteSession::class, parentColumns = ["id"], childColumns = ["sessionId"],
        onDelete = ForeignKey.CASCADE)],
    indices = [Index(value = ["sessionId", "elapsedNanos"], unique = true), Index("deliveredTo"), Index("observedAt")])
data class RoutePoint(
    @PrimaryKey val id: String,
    val sessionId: String,
    val observedAt: Long,
    val receivedAt: Long,
    val elapsedNanos: Long,
    val latitude: Double,
    val longitude: Double,
    val accuracyMeters: Float?,
    val provider: String,
    val precisePermission: Boolean,
    val profile: String,
    val intervalSeconds: Int,
    val gapBefore: Boolean,
    val zone: String,
    val mock: Boolean,
    @ColumnInfo(defaultValue = "''") val deliveredTo: String = "",
    @ColumnInfo(defaultValue = "0") val rejected: Boolean = false,
)

@Entity(tableName = "route_exclusions")
data class RouteExclusion(@PrimaryKey val id: String, val startMs: Long, val endMs: Long)

data class RecordedRouteBoundaries(val previous: Long?, val next: Long?)
data class LocalRouteCalendarDay(val day: Int, val phone: Boolean, val erased: Boolean)
data class RouteTimeWindow(val startMs: Long, val endMs: Long)
data class RouteDayPoints(val points: Int, val precise: Int, val resumed: Int)
data class RouteWeekSnapshot(val sessions: List<RouteTimeWindow>, val exclusions: List<RouteTimeWindow>, val days: List<RouteDayPoints>)
data class RouteExportFix(val latitude: Double, val longitude: Double, val observedAt: Long, val startsSegment: Boolean)

data class MapFix(val latitude: Double, val longitude: Double, val startsSegment: Boolean,
    val observedAt: Long, val elapsedNanos: Long, val accuracyMeters: Float?, val intervalSeconds: Int,
    val id: String, val correctedMode: String?)

@Entity(tableName = "named_places")
data class NamedPlace(@PrimaryKey val id: String, val name: String, val latitude: Double, val longitude: Double,
    val radiusMeters: Int)

@Entity(tableName = "travel_corrections", primaryKeys = ["fromId", "toId"],
    foreignKeys = [ForeignKey(entity = RoutePoint::class, parentColumns = ["id"], childColumns = ["fromId"],
        onDelete = ForeignKey.CASCADE), ForeignKey(entity = RoutePoint::class, parentColumns = ["id"],
        childColumns = ["toId"], onDelete = ForeignKey.CASCADE)], indices = [Index("toId")])
data class TravelCorrection(val fromId: String, val toId: String, val mode: String, val editedAt: Long)

private const val ROUTE_FIX_QUERY = """WITH fixes AS (
        SELECT id, sessionId, elapsedNanos, latitude, longitude, observedAt, gapBefore, accuracyMeters, intervalSeconds,
               lag(id) OVER (PARTITION BY sessionId ORDER BY elapsedNanos) AS previousId,
               lag(observedAt) OVER (PARTITION BY sessionId ORDER BY elapsedNanos) AS previousTime
        FROM route_points WHERE observedAt>=:start AND observedAt<:end)
        SELECT id, latitude, longitude, observedAt, elapsedNanos, accuracyMeters, intervalSeconds, mode AS correctedMode,
        (previousTime IS NULL OR gapBefore OR EXISTS (
            SELECT 1 FROM route_exclusions
            WHERE startMs<max(previousTime,observedAt) AND endMs>min(previousTime,observedAt)
        )) AS startsSegment FROM fixes LEFT JOIN travel_corrections ON fromId=previousId AND toId=id
        ORDER BY sessionId, elapsedNanos"""

@Dao
interface RouteHistory {
    @Query("SELECT * FROM named_places ORDER BY name COLLATE NOCASE, id")
    fun places(): Flow<List<NamedPlace>>

    @Upsert suspend fun savePlace(place: NamedPlace)

    @Query("DELETE FROM named_places WHERE id=:id") suspend fun deletePlace(id: String)

    @Insert fun begin(session: RouteSession)
    @Insert fun insertPoint(point: RoutePoint)

    @Query("""UPDATE route_sessions SET pointCount=pointCount+1, gapCount=gapCount+:gap, lastReceived=:received
        WHERE id=:id AND endedAt IS NULL AND NOT EXISTS
        (SELECT 1 FROM route_exclusions WHERE :observed>=startMs AND :observed<endMs)""")
    fun countPoint(id: String, gap: Int, received: Long, observed: Long): Int

    @Transaction fun record(point: RoutePoint) {
        if (countPoint(point.sessionId, if (point.gapBefore) 1 else 0, point.receivedAt, point.observedAt) == 1) insertPoint(point)
    }

    @Query("UPDATE route_sessions SET profile=:profile, intervalSeconds=:seconds WHERE id=:id AND endedAt IS NULL")
    fun profile(id: String, profile: String, seconds: Int)

    @Query("UPDATE route_sessions SET endedAt=:at, endReason=:reason WHERE id=:id AND endedAt IS NULL")
    fun end(id: String, at: Long, reason: String)

    // A killed process cannot announce its end. Close at the last known observation receipt.
    @Query("""UPDATE route_sessions SET endedAt=coalesce(lastReceived,startedAt),
        endReason=CASE WHEN boot!=:boot THEN 'reboot' WHEN :permitted=0 THEN 'permission' ELSE 'interrupted' END
        WHERE endedAt IS NULL AND (:active IS NULL OR id!=:active)""")
    fun recover(active: String?, boot: Int, permitted: Boolean)

    @Query("SELECT * FROM route_sessions ORDER BY rowid DESC LIMIT 10")
    fun recent(): Flow<List<RouteSession>>

    @Query(ROUTE_FIX_QUERY)
    suspend fun routeSnapshot(start: Long, end: Long): List<MapFix>

    @Query(ROUTE_FIX_QUERY)
    fun mapFixes(start: Long, end: Long): Flow<List<MapFix>>

    @Query("""WITH fixes AS (
        SELECT sessionId,elapsedNanos,observedAt,latitude,longitude,mock,gapBefore,intervalSeconds,
            lag(observedAt) OVER acquisition AS previousAt,lag(elapsedNanos) OVER acquisition AS previousElapsed,
            lag(mock) OVER acquisition AS previousMock,lag(intervalSeconds) OVER acquisition AS previousInterval
        FROM route_points p WHERE observedAt>=:start AND observedAt<:end
            AND NOT EXISTS(SELECT 1 FROM route_exclusions e WHERE p.observedAt>=e.startMs AND p.observedAt<e.endMs)
        WINDOW acquisition AS (PARTITION BY sessionId ORDER BY elapsedNanos)
    ) SELECT latitude,longitude,observedAt,
        (previousAt IS NULL OR gapBefore OR previousMock OR observedAt<=previousAt
            OR abs(observedAt-previousAt-(elapsedNanos-previousElapsed)/1000000)>5000
            OR observedAt-previousAt>(max(previousInterval,intervalSeconds)*2+30)*1000
            OR EXISTS(SELECT 1 FROM route_exclusions e WHERE e.startMs<observedAt AND e.endMs>previousAt)) AS startsSegment
    FROM fixes WHERE NOT mock ORDER BY sessionId,elapsedNanos""")
    suspend fun exportFixes(start: Long, end: Long): List<RouteExportFix>

    @Query("""SELECT
        (SELECT observedAt FROM route_points WHERE observedAt < :start AND mock = 0 ORDER BY observedAt DESC LIMIT 1) AS previous,
        (SELECT observedAt FROM route_points WHERE observedAt >= :end AND mock = 0 ORDER BY observedAt LIMIT 1) AS next""")
    fun recordedBoundaries(start: Long, end: Long): Flow<RecordedRouteBoundaries>

    @RawQuery(observedEntities = [RoutePoint::class, RouteExclusion::class])
    fun calendarDays(query: SupportSQLiteQuery): Flow<List<LocalRouteCalendarDay>>

    @Query("""SELECT startedAt AS startMs, min(coalesce(endedAt,:until),:until) AS endMs FROM route_sessions
        WHERE startedAt < :until AND coalesce(endedAt,:until) > :from""")
    suspend fun recordingWindows(from: Long, until: Long): List<RouteTimeWindow>

    @Query("SELECT startMs, endMs FROM route_exclusions WHERE startMs < :until AND endMs > :from")
    suspend fun exclusionWindows(from: Long, until: Long): List<RouteTimeWindow>

    @Query("""SELECT count(*) AS points, count(CASE WHEN accuracyMeters BETWEEN 0 AND 50 THEN 1 END) AS precise,
        count(CASE WHEN gapBefore THEN 1 END) AS resumed
        FROM route_points WHERE observedAt >= :from AND observedAt < :until AND mock = 0""")
    suspend fun recordedDayPoints(from: Long, until: Long): RouteDayPoints

    @Transaction suspend fun weekSnapshot(days: List<RouteTimeWindow>): RouteWeekSnapshot {
        val from = days.first().startMs
        val until = days.last().endMs
        return RouteWeekSnapshot(recordingWindows(from, until), exclusionWindows(from, until),
            days.map { recordedDayPoints(it.startMs, it.endMs) })
    }

    @Insert(onConflict = OnConflictStrategy.REPLACE) suspend fun saveTravelCorrections(items: List<TravelCorrection>)
    @Query("DELETE FROM travel_corrections WHERE fromId=:from AND toId=:to")
    suspend fun removeTravelCorrection(from: String, to: String)

    @Query("""DELETE FROM travel_corrections WHERE EXISTS (
        SELECT 1 FROM route_points a, route_points b WHERE a.id=fromId AND b.id=toId
        AND :start<max(a.observedAt,b.observedAt) AND :end>min(a.observedAt,b.observedAt))""")
    suspend fun clearCrossingCorrections(start: Long, end: Long)

    @Query("DELETE FROM route_sessions WHERE endedAt IS NOT NULL")
    suspend fun eraseFinished()

    @Query("SELECT * FROM route_points WHERE deliveredTo<:grant OR deliveredTo>:grant LIMIT 96")
    suspend fun pending(grant: String): List<RoutePoint>

    @Query("SELECT count(*) FROM route_points WHERE id IN (:ids)")
    suspend fun remaining(ids: List<String>): Int

    @Query("SELECT count(*) FROM route_points WHERE deliveredTo<:grant OR deliveredTo>:grant")
    fun pendingCount(grant: String): Flow<Int>

    @Query("SELECT count(*) FROM route_points WHERE rejected=1 AND deliveredTo=:grant")
    fun rejectedCount(grant: String): Flow<Int>

    @Query("UPDATE route_points SET deliveredTo=:grant, rejected=:rejected WHERE id IN (:ids)")
    suspend fun acknowledge(ids: List<String>, grant: String, rejected: Boolean)

    @Insert(onConflict = OnConflictStrategy.IGNORE) suspend fun addExclusion(period: RouteExclusion): Long

    @Query("SELECT DISTINCT sessionId FROM route_points WHERE observedAt>=:start AND observedAt<:end")
    suspend fun affected(start: Long, end: Long): List<String>

    @Query("DELETE FROM route_points WHERE observedAt>=:start AND observedAt<:end")
    suspend fun erasePeriod(start: Long, end: Long)

    @Query("""UPDATE route_sessions SET pointCount=(SELECT count(*) FROM route_points WHERE sessionId=:id),
        gapCount=(SELECT count(*) FROM route_points WHERE sessionId=:id AND gapBefore=1),
        lastReceived=(SELECT receivedAt FROM route_points WHERE sessionId=:id ORDER BY elapsedNanos DESC LIMIT 1) WHERE id=:id""")
    suspend fun recount(id: String)

    @Query("DELETE FROM route_sessions WHERE endedAt IS NOT NULL AND pointCount=0 AND startedAt>=:start AND endedAt<:end")
    suspend fun eraseEmpty(start: Long, end: Long)

    @Transaction suspend fun exclude(period: RouteExclusion) {
        if (addExclusion(period) == -1L) return
        val sessions = affected(period.startMs, period.endMs)
        clearCrossingCorrections(period.startMs, period.endMs)
        erasePeriod(period.startMs, period.endMs)
        sessions.forEach { recount(it) }
        eraseEmpty(period.startMs, period.endMs)
    }
}
