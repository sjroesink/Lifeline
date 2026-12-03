package ink.roes.lifeline

import androidx.room.*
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
    indices = [Index(value = ["sessionId", "elapsedNanos"], unique = true)])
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
)

@Dao
interface RouteHistory {
    @Insert fun begin(session: RouteSession)
    @Insert fun insertPoint(point: RoutePoint)

    @Query("""UPDATE route_sessions SET pointCount=pointCount+1, gapCount=gapCount+:gap, lastReceived=:received
        WHERE id=:id AND endedAt IS NULL""")
    fun countPoint(id: String, gap: Int, received: Long): Int

    @Transaction fun record(point: RoutePoint) {
        if (countPoint(point.sessionId, if (point.gapBefore) 1 else 0, point.receivedAt) == 1) insertPoint(point)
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

    @Query("DELETE FROM route_sessions WHERE endedAt IS NOT NULL")
    suspend fun eraseFinished()
}
