package ink.roes.lifeline

import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId

internal data class RouteWeekDay(val day: LocalDate, val recordingMs: Long, val points: RouteDayPoints, val erased: Boolean)

internal suspend fun RouteHistory.routeWeek(now: Instant, zone: ZoneId): List<RouteWeekDay> {
    val today = now.atZone(zone).toLocalDate()
    val days = (6L downTo 0).map(today::minusDays)
    val windows = days.map { day ->
        RouteTimeWindow(day.routeMidnight(zone), minOf(day.plusDays(1).routeMidnight(zone), now.toEpochMilli()))
    }
    val snapshot = weekSnapshot(windows)
    val sessions = mergeRouteWindows(snapshot.sessions)
    val exclusions = mergeRouteWindows(snapshot.exclusions)
    return days.indices.reversed().map { index ->
        val dayWindow = windows[index]
        val kept = sessions.mapNotNull { overlap(it, dayWindow) }.sumOf { session ->
            duration(session) - exclusions.sumOf { erased -> overlap(session, erased)?.let(::duration) ?: 0L }
        }
        RouteWeekDay(days[index], kept, snapshot.days[index], exclusions.any { overlap(it, dayWindow) != null })
    }
}

private fun duration(window: RouteTimeWindow) = window.endMs - window.startMs

private fun overlap(first: RouteTimeWindow, second: RouteTimeWindow): RouteTimeWindow? {
    val start = maxOf(first.startMs, second.startMs)
    val end = minOf(first.endMs, second.endMs)
    return if (end > start) RouteTimeWindow(start, end) else null
}

private fun mergeRouteWindows(windows: List<RouteTimeWindow>): List<RouteTimeWindow> {
    val merged = mutableListOf<RouteTimeWindow>()
    for (window in windows.filter { it.endMs > it.startMs }.sortedBy { it.startMs }) {
        val last = merged.lastOrNull()
        if (last == null || window.startMs > last.endMs) merged.add(window)
        else merged[merged.lastIndex] = last.copy(endMs = maxOf(last.endMs, window.endMs))
    }
    return merged
}
