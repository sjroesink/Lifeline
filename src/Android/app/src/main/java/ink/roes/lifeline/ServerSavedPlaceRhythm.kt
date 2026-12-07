package ink.roes.lifeline

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.*
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import java.time.DayOfWeek
import java.time.Instant
import java.time.LocalTime
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.TextStyle
import java.util.Locale

private val reportLocale = Locale.forLanguageTag("nl")
private val reportDate = DateTimeFormatter.ofPattern("EEE d MMM", reportLocale)
private val clockMinute = DateTimeFormatter.ofPattern("HH:mm", reportLocale)

@Composable
internal fun ServerSavedPlaceRhythm(report: SavedPlaceSummary, name: String, onOpen: (PlaceSearchMatch) -> Unit) {
    LazyColumn(Modifier.fillMaxWidth().heightIn(max = 310.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
        item {
            Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Text(stringResource(R.string.server_location_rhythm_weekdays), style = MaterialTheme.typography.titleSmall)
                Text(stringResource(R.string.server_location_rhythm_method, report.zone.id), style = MaterialTheme.typography.bodySmall)
            }
        }
        items(report.weekdays, key = { "weekday-${it.isoDay}" }) { weekday ->
            OutlinedCard(Modifier.fillMaxWidth()) {
                Column(Modifier.padding(10.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    Text(DayOfWeek.of(weekday.isoDay).getDisplayName(TextStyle.FULL, reportLocale), style = MaterialTheme.typography.titleSmall)
                    RhythmPattern(R.string.server_location_rhythm_first_departure, weekday.departure)
                    RhythmPattern(R.string.server_location_rhythm_last_arrival, weekday.arrival)
                }
            }
        }
        item {
            Text(stringResource(R.string.server_location_rhythm_daily), style = MaterialTheme.typography.titleSmall)
        }
        items(report.days, key = { it.day.toString() }) { row ->
            OutlinedCard(Modifier.fillMaxWidth()) {
                Column(Modifier.padding(10.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    Text(reportDate.format(row.day), style = MaterialTheme.typography.titleSmall)
                    RhythmTransition(R.string.server_location_rhythm_first_departure, row.firstDeparture, report.zone, name, onOpen)
                    RhythmTransition(R.string.server_location_rhythm_last_arrival, row.lastArrival, report.zone, name, onOpen)
                    val coverage = listOfNotNull(
                        if (!row.hasLocationData && row.firstDeparture == null && row.lastArrival == null)
                            stringResource(R.string.server_location_calendar_empty) else null,
                        if (row.erased) stringResource(R.string.server_location_calendar_erased) else null,
                        if (row.truncated) stringResource(R.string.server_location_place_summary_truncated) else null,
                    ).joinToString(" · ")
                    if (coverage.isNotEmpty()) Text(coverage, style = MaterialTheme.typography.labelSmall)
                }
            }
        }
    }
}

@Composable
private fun RhythmPattern(label: Int, pattern: SavedPlaceClockPattern) {
    fun minute(time: Int) = LocalTime.ofSecondOfDay(time * 60L).format(clockMinute)
    val time = when {
        pattern.days == 0 -> stringResource(R.string.server_location_rhythm_no_time)
        pattern.dispersed -> stringResource(R.string.server_location_rhythm_dispersed)
        pattern.medianMinute == null || pattern.firstMinute == null || pattern.lastMinute == null ->
            stringResource(R.string.server_location_rhythm_sparse)
        pattern.firstMinute == pattern.lastMinute -> minute(pattern.medianMinute)
        else -> "${minute(pattern.medianMinute)} · ${minute(pattern.firstMinute)}–${minute(pattern.lastMinute)}"
    }
    Text(stringResource(label) + " · " + time, style = MaterialTheme.typography.bodySmall)
    if (pattern.days > 0)
        Text(stringResource(R.string.server_location_rhythm_coverage, pattern.days, pattern.estimatedDays),
            style = MaterialTheme.typography.labelSmall)
}

@Composable
private fun RhythmTransition(label: Int, time: SavedPlaceTransition?, zone: ZoneId, name: String,
    onOpen: (PlaceSearchMatch) -> Unit) {
    val caption = stringResource(label)
    if (time == null) {
        Text("$caption · —", style = MaterialTheme.typography.bodySmall)
        return
    }
    val clock = remember(zone) { DateTimeFormatter.ofPattern("HH:mm 'UTC'xxx", reportLocale).withZone(zone) }
    val first = clock.format(Instant.ofEpochMilli(time.fromMs))
    val last = clock.format(Instant.ofEpochMilli(time.toMs))
    val display = if (first == last) first else "$first – $last"
    val detail = if (time.estimated) stringResource(R.string.server_location_rhythm_estimate, display) else display
    TextButton(onClick = { onOpen(PlaceSearchMatch(time.visitId, name, time.visitDay, time.fromMs)) },
        contentPadding = PaddingValues(0.dp)) {
        Text("$caption · $detail", style = MaterialTheme.typography.bodySmall)
    }
}
