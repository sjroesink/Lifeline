package ink.roes.lifeline

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale

private val minimumSummaryDay = LocalDate.of(1970, 1, 1)

@Composable
internal fun ServerSavedPlaceSummary(phone: PhoneConnection, place: SavedLocationPlace, day: LocalDate,
    onOpen: (PlaceSearchMatch) -> Unit, onDismiss: () -> Unit, onAccessLost: (ServerLocationState<Nothing>) -> Unit) {
    val defaultStart = maxOf(minimumSummaryDay, day.minusDays(6))
    var from by remember { mutableStateOf(defaultStart) }
    var to by remember { mutableStateOf(day) }
    var query by remember { mutableStateOf(from to to) }
    var attempt by remember { mutableIntStateOf(0) }
    var rhythm by remember { mutableStateOf(false) }
    var state by remember { mutableStateOf<ServerLocationState<SavedPlaceSummary>>(ServerLocationState.Loading) }
    val valid = from >= minimumSummaryDay && to.year <= 9998 && to.toEpochDay() - from.toEpochDay() in 0L..30L
    LaunchedEffect(query, attempt, place.id) {
        state = ServerLocationState.Loading
        state = loadSavedPlaceSummary(phone, place.id, query.first, query.second)
        when (state) {
            ServerLocationState.Unpaired -> onAccessLost(ServerLocationState.Unpaired)
            ServerLocationState.Forbidden -> onAccessLost(ServerLocationState.Forbidden)
            else -> Unit
        }
    }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.server_location_place_summary)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(place.name, style = MaterialTheme.typography.titleSmall)
                LocationSearchDates(day, from, to) { start, end ->
                    from = start ?: defaultStart
                    to = end ?: day
                }
                Button(onClick = { query = from to to; attempt++ }, enabled = valid && state != ServerLocationState.Loading) {
                    Text(stringResource(R.string.server_location_place_summary_show))
                }
                if (!valid) Text(stringResource(R.string.server_location_place_summary_dates), color = MaterialTheme.colorScheme.error)
                when (val current = state) {
                    ServerLocationState.Loading -> LinearProgressIndicator(Modifier.fillMaxWidth())
                    is ServerLocationState.Data -> if (query == (from to to)) {
                        val report = current.report
                        if (report.weekdays.isNotEmpty()) SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
                            listOf(R.string.server_location_rhythm_visits_tab, R.string.server_location_rhythm_tab).forEachIndexed { index, label ->
                                SegmentedButton(selected = rhythm == (index == 1), onClick = { rhythm = index == 1 },
                                    shape = SegmentedButtonDefaults.itemShape(index, 2)) { Text(stringResource(label)) }
                            }
                        }
                        if (rhythm && report.weekdays.isNotEmpty()) {
                            ServerSavedPlaceRhythm(report, place.name, onOpen)
                        } else {
                            Text(stringResource(R.string.server_location_place_summary_days, report.days.count { it.visits > 0 }),
                                style = MaterialTheme.typography.titleSmall)
                            Text(stringResource(R.string.server_location_place_summary_detail), style = MaterialTheme.typography.bodySmall)
                            LazyColumn(Modifier.fillMaxWidth().heightIn(max = 260.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                                items(report.days, key = { it.day.toString() }) { row ->
                                    SavedPlaceDayCard(row, report.zone, place.name, onOpen)
                                }
                            }
                        }
                    }
                    else -> Text(stringResource(R.string.server_location_place_summary_failed))
                }
            }
        },
        confirmButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) } },
    )
}

@Composable
private fun SavedPlaceDayCard(row: SavedPlaceDay, zone: ZoneId, name: String, onOpen: (PlaceSearchMatch) -> Unit) {
    val date = remember { DateTimeFormatter.ofPattern("EEE d MMM", Locale.forLanguageTag("nl")) }.format(row.day)
    val clock = remember(zone) { DateTimeFormatter.ofPattern("HH:mm 'UTC'xxx").withZone(zone) }
    fun render(at: Long?) = at?.let { clock.format(Instant.ofEpochMilli(it)) } ?: "—"
    val evidence = listOfNotNull(
        stringResource(if (row.hasLocationData) R.string.server_location_place_summary_recorded else R.string.server_location_place_summary_empty),
        if (row.erased) stringResource(R.string.server_location_place_summary_erased) else null,
        if (row.estimated) stringResource(R.string.server_location_place_summary_estimated) else null,
        if (row.unknownEnd) stringResource(R.string.server_location_departure_unknown) else null,
        if (row.truncated) stringResource(R.string.server_location_place_summary_truncated) else null,
    ).joinToString(" · ")
    OutlinedCard(modifier = Modifier.fillMaxWidth()) {
        Column(Modifier.padding(10.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
            val id = row.visitId
            if (id == null) Text(date, style = MaterialTheme.typography.titleSmall)
            else TextButton(onClick = { onOpen(PlaceSearchMatch(id, name, row.day, row.arrivalMs ?: 0)) },
                contentPadding = PaddingValues(0.dp)) { Text(date) }
            Text(stringResource(R.string.server_location_place_summary_visits, row.visits), style = MaterialTheme.typography.bodySmall)
            if (row.visits > 0) {
                Text(stringResource(R.string.server_location_place_summary_times, render(row.arrivalMs), render(row.departureMs)),
                    style = MaterialTheme.typography.bodySmall)
                Text(stringResource(R.string.server_location_place_summary_stay, row.stayMs?.let { locationElapsed(it) } ?: "—"),
                    style = MaterialTheme.typography.bodySmall)
            }
            Text(evidence, style = MaterialTheme.typography.labelSmall)
        }
    }
}
