package ink.roes.lifeline

import android.database.SQLException
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.sqlite.db.SimpleSQLiteQuery
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.catch

internal fun LocalDate.routeMidnight(zone: ZoneId): Long = atStartOfDay(zone).toInstant().toEpochMilli()

internal fun RouteHistory.localCalendarMonth(month: LocalDate, zone: ZoneId): Flow<List<LocalRouteCalendarDay>> {
    val ranges = (1..month.lengthOfMonth()).map { day ->
        val date = month.withDayOfMonth(day)
        listOf(day.toLong(), date.routeMidnight(zone), date.plusDays(1).routeMidnight(zone))
    }
    val bindings = ranges.joinToString(",") { "(?,?,?)" }
    // Test each local-day window in SQLite rather than loading its location records into the calendar.
    return calendarDays(SimpleSQLiteQuery("""
        WITH dates(day, start, end) AS (VALUES $bindings)
        SELECT day,
            EXISTS(SELECT 1 FROM route_points WHERE observedAt >= dates.start AND observedAt < dates.end AND mock = 0) AS phone,
            (start < end AND EXISTS(SELECT 1 FROM route_exclusions WHERE startMs < dates.end AND endMs > dates.start)) AS erased
        FROM dates ORDER BY day
    """.trimIndent(), ranges.flatten().toTypedArray()))
}

@Composable
internal fun LocalRouteCalendar(history: RouteHistory, day: LocalDate, zone: ZoneId, openDay: (LocalDate) -> Unit, dismiss: () -> Unit) {
    var month by remember { mutableStateOf(day.withDayOfMonth(1).coerceIn(firstLocationMonth, lastLocationMonth)) }
    var reload by remember { mutableIntStateOf(0) }
    var report by remember(month, zone, reload) { mutableStateOf<List<LocationCalendarDay>?>(null) }
    var boundaries by remember(day, zone, reload) { mutableStateOf<RecordedRouteBoundaries?>(null) }
    var monthFailed by remember(month, zone, reload) { mutableStateOf(false) }
    var boundariesFailed by remember(day, zone, reload) { mutableStateOf(false) }
    LaunchedEffect(history, month, zone, reload) {
        history.localCalendarMonth(month, zone).catch {
            if (it is SQLException) monthFailed = true else throw it
        }.collect { rows -> report = rows.map { LocationCalendarDay(it.day, false, it.phone, it.erased, false) } }
    }
    LaunchedEffect(history, day, zone, reload) {
        history.recordedBoundaries(day.routeMidnight(zone), day.plusDays(1).routeMidnight(zone)).catch {
            if (it is SQLException) boundariesFailed = true else throw it
        }.collect { boundaries = it }
    }
    fun date(at: Long?) = at?.let { Instant.ofEpochMilli(it).atZone(zone).toLocalDate() }
    LocationCalendarDialog(day, month, report, date(boundaries?.previous), date(boundaries?.next),
        onMonth = { month = it }, onDay = openDay, onDismiss = dismiss, local = true) {
        when {
            monthFailed || boundariesFailed -> TextButton(onClick = { reload++ }) {
                Text(stringResource(R.string.server_location_calendar_failed))
            }
            report == null || boundaries == null -> LinearProgressIndicator(Modifier.fillMaxWidth())
        }
    }
}
