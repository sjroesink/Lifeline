package ink.roes.lifeline

import android.location.Location
import kotlin.math.abs

// Include one maximum recording gap on either side to resolve intervals crossing local midnight.
internal const val VISIT_MARGIN_MS = (2 * 7200 + 30) * 1000L + 5000

internal data class PlaceVisit(val place: NamedPlace, val first: Long, val last: Long,
    val arrivalAfter: Long?, val departureBy: Long?)

internal data class VisitDay(val visits: List<PlaceVisit>, val uncertainFixes: Int)

private data class PlaceMatch(val place: NamedPlace?, val uncertain: Boolean = false)

private fun matchPlace(fix: MapFix, places: List<NamedPlace>): PlaceMatch {
    val accuracy = fix.accuracyMeters ?: return PlaceMatch(null, true)
    var match: NamedPlace? = null
    val distance = FloatArray(1)
    for (place in places) {
        Location.distanceBetween(fix.latitude, fix.longitude, place.latitude, place.longitude, distance)
        if (distance[0] - accuracy > place.radiusMeters) continue
        if (match != null || distance[0] + accuracy > place.radiusMeters) return PlaceMatch(null, true)
        match = place
    }
    return PlaceMatch(match)
}

internal fun consecutive(previous: MapFix, next: MapFix): Boolean {
    val elapsed = (next.elapsedNanos - previous.elapsedNanos) / 1_000_000L
    val clock = next.observedAt - previous.observedAt
    val maxGap = (2L * maxOf(previous.intervalSeconds, next.intervalSeconds) + 30) * 1000
    return !next.startsSegment && elapsed in 1..maxGap && clock > 0 && abs(clock - elapsed) <= 5000
}

internal fun deriveVisits(fixes: List<MapFix>, places: List<NamedPlace>, start: Long, end: Long): VisitDay {
    val visits = mutableListOf<PlaceVisit>()
    var active: PlaceVisit? = null
    var previous: MapFix? = null
    var previousKnown = false
    var uncertain = 0
    fun finish(departureBy: Long?) {
        val visit = active ?: return
        if (visit.first < end && visit.last >= start) {
            visits += visit.copy(first = maxOf(start, visit.first), last = minOf(end, visit.last),
                arrivalAfter = visit.arrivalAfter?.takeIf { visit.first >= start },
                departureBy = departureBy?.takeIf { visit.last < end })
        }
        active = null
    }
    for (fix in fixes) {
        val before = previous
        val linked = before != null && consecutive(before, fix)
        val match = matchPlace(fix, places)
        if (match.uncertain && fix.observedAt in start until end) uncertain++
        if (!linked || active?.place != match.place) {
            finish(fix.observedAt.takeIf { linked && !match.uncertain })
        }
        if (match.place != null) {
            active = active?.copy(last = fix.observedAt) ?: PlaceVisit(match.place, fix.observedAt,
                fix.observedAt, before?.observedAt?.takeIf { linked && previousKnown }, null)
        }
        previous = fix
        previousKnown = !match.uncertain
    }
    finish(null)
    return VisitDay(visits.sortedBy { it.first }, uncertain)
}
