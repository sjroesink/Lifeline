package ink.roes.lifeline

import android.location.Location
import androidx.room.withTransaction

internal const val TRAVEL_ESTIMATE_VERSION = 1

internal enum class TravelMode(val label: Int) {
    WALK(R.string.travel_walk), CYCLE(R.string.travel_cycle), VEHICLE(R.string.travel_vehicle),
    CAR(R.string.travel_car), TRAIN(R.string.travel_train), OTHER(R.string.travel_other),
    NONE(R.string.travel_none), UNKNOWN(R.string.travel_unknown)
}

internal data class TravelEdge(val from: String, val to: String, val start: Long, val end: Long)
internal data class TripSpan(val start: Long, val end: Long, val mode: TravelMode, val manual: Boolean,
    val edges: List<TravelEdge>)

private fun estimateMode(a: MapFix, b: MapFix): TravelMode? {
    val accuracyA = a.accuracyMeters ?: return null
    val accuracyB = b.accuracyMeters ?: return null
    val distance = FloatArray(1)
    Location.distanceBetween(a.latitude, a.longitude, b.latitude, b.longitude, distance)
    val error = accuracyA + accuracyB
    if (distance[0] <= error) return null
    val seconds = (b.elapsedNanos - a.elapsedNanos) / 1e9
    val low = (distance[0] - error) / seconds
    val high = (distance[0] + error) / seconds
    return when {
        high < 0.6 -> null
        seconds > 180 -> TravelMode.UNKNOWN
        low >= 8 -> TravelMode.VEHICLE
        low >= 2.2 && high < 8 -> TravelMode.CYCLE
        low >= 0.6 && high < 2.2 -> TravelMode.WALK
        else -> TravelMode.UNKNOWN
    }
}

internal fun deriveTrips(fixes: List<MapFix>, start: Long, end: Long): List<TripSpan> {
    val trips = mutableListOf<TripSpan>()
    var edges = mutableListOf<TravelEdge>()
    var first = 0L
    var last = 0L
    var mode = TravelMode.UNKNOWN
    var manual = false
    fun finish() {
        if (edges.isNotEmpty()) trips.add(TripSpan(first, last, mode, manual, edges))
        edges = mutableListOf()
    }
    for (i in 1 until fixes.size) {
        val a = fixes[i - 1]
        val b = fixes[i]
        if (b.observedAt <= start || a.observedAt >= end || !consecutive(a, b)) {
            finish()
            continue
        }
        val correction = b.correctedMode?.let { code -> TravelMode.entries.find { it.name == code } }
        val current = correction ?: estimateMode(a, b)
        if (current != mode || manual != (correction != null)) finish()
        if (current == null) continue
        if (edges.isEmpty()) first = maxOf(start, a.observedAt)
        last = minOf(end, b.observedAt)
        mode = current
        manual = correction != null
        edges.add(TravelEdge(a.id, b.id, a.observedAt, b.observedAt))
    }
    finish()
    return trips.sortedBy { it.start }
}

internal suspend fun correctTrip(db: JournalDatabase, trip: TripSpan, start: Long, end: Long,
    choice: TravelMode?, selection: IntRange = trip.edges.indices): Boolean = db.withTransaction {
    require(!selection.isEmpty() && selection.first >= 0 && selection.last < trip.edges.size)
    val routes = db.routes()
    val current = routes.routeSnapshot(start - VISIT_MARGIN_MS, end + VISIT_MARGIN_MS)
    // Validate the same evidence and prior choice under the write lock, including concurrent erasure.
    if (trip !in deriveTrips(current, start, end)) return@withTransaction false
    val selected = trip.edges.subList(selection.first, selection.last + 1)
    if (choice == null) {
        for (edge in selected) routes.removeTravelCorrection(edge.from, edge.to)
    } else {
        val now = System.currentTimeMillis()
        routes.saveTravelCorrections(selected.map { TravelCorrection(it.from, it.to, choice.name, now) })
    }
    true
}
