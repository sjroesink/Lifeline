package ink.roes.lifeline

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.util.Locale

private val minimumTravelDay = LocalDate.of(1970, 1, 1)
private val travelDateFormat = DateTimeFormatter.ofPattern("EEE d MMM", Locale.forLanguageTag("nl"))
private val travelModes = locationModeOptions + ("VEHICLE" to R.string.server_location_travel_vehicle)

@Composable
internal fun ServerTravelSummary(phone: PhoneConnection, day: LocalDate, onOpen: (LocalDate) -> Unit,
    onDismiss: () -> Unit, onAccessLost: (ServerLocationState<Nothing>) -> Unit) {
    val defaultStart = maxOf(minimumTravelDay, day.minusDays(6))
    var from by remember { mutableStateOf(defaultStart) }
    var to by remember { mutableStateOf(day) }
    var mode by remember { mutableStateOf<String?>("WALKING") }
    var query by remember { mutableStateOf(from to to) }
    var attempt by remember { mutableIntStateOf(0) }
    var state by remember { mutableStateOf<ServerLocationState<TravelSummary>>(ServerLocationState.Loading) }
    val valid = from >= minimumTravelDay && to.year <= 9998 && to.toEpochDay() - from.toEpochDay() in 0L..30L
    LaunchedEffect(query, attempt) {
        state = ServerLocationState.Loading
        state = loadTravelSummary(phone, query.first, query.second)
        when (state) {
            ServerLocationState.Unpaired -> onAccessLost(ServerLocationState.Unpaired)
            ServerLocationState.Forbidden -> onAccessLost(ServerLocationState.Forbidden)
            else -> Unit
        }
    }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.server_travel_summary)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                LocationSearchDates(day, from, to) { start, end ->
                    from = start ?: defaultStart
                    to = end ?: day
                }
                SearchFilter(mode, R.string.server_trip_search_all_modes, travelModes, true, Modifier.fillMaxWidth()) { mode = it }
                if (!valid) Text(stringResource(R.string.server_location_place_summary_dates), color = MaterialTheme.colorScheme.error)
                when (val current = state) {
                    ServerLocationState.Loading -> LinearProgressIndicator(Modifier.fillMaxWidth())
                    is ServerLocationState.Data -> if (query == (from to to)) {
                        val report = current.report
                        LazyColumn(Modifier.fillMaxWidth().heightIn(max = 300.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                            item {
                                Text(stringResource(R.string.server_travel_summary_detail, report.zone.id),
                                    style = MaterialTheme.typography.bodySmall)
                            }
                            if (mode != "UNKNOWN") item {
                                Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                                    Text(stringResource(R.string.server_travel_summary_comparison), style = MaterialTheme.typography.bodySmall)
                                    TravelComparison(R.string.server_travel_summary_weekdays, report.weekdays, mode)
                                    TravelComparison(R.string.server_travel_summary_weekend, report.weekend, mode)
                                }
                            }
                            items(report.days, key = { it.day.toString() }) { row -> TravelSummaryCard(row, mode, onOpen) }
                        }
                    }
                    else -> Text(stringResource(R.string.server_location_place_summary_failed))
                }
            }
        },
        confirmButton = {
            Button(onClick = { query = from to to; attempt++ }, enabled = valid && state != ServerLocationState.Loading) {
                Text(stringResource(R.string.server_location_place_summary_show))
            }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) } },
    )
}

@Composable
private fun TravelComparison(label: Int, group: TravelSummaryGroup, mode: String?) {
    val count = group.classifiedDays
    val total = if (mode == null) group.durationByModeMs.values.sum() else group.durationByModeMs[mode] ?: 0
    val average = if (count == 0) stringResource(R.string.server_travel_summary_no_comparison)
        else pluralStringResource(R.plurals.server_travel_summary_average, count, locationElapsed(total / count), count)
    Text(stringResource(label), style = MaterialTheme.typography.titleSmall)
    Text(average, style = MaterialTheme.typography.bodySmall)
}

@Composable
private fun TravelSummaryCard(row: TravelSummaryDay, mode: String?, onOpen: (LocalDate) -> Unit) {
    val selected = if (mode == null) row.modes.values else listOfNotNull(row.modes[mode])
    val duration = selected.sumOf { it.durationMs }
    val estimated = selected.sumOf { it.phoneEstimateMs }
    val unknown = row.modes["UNKNOWN"]?.durationMs ?: 0
    val evidence = listOfNotNull(
        if (!row.hasLocationData) stringResource(R.string.server_location_calendar_empty)
        else if (row.modes.isEmpty()) stringResource(R.string.server_travel_summary_no_trip) else null,
        if (row.erased) stringResource(R.string.server_location_calendar_erased) else null,
        if (row.truncated) stringResource(R.string.server_location_place_summary_truncated) else null,
        if (estimated > 0) stringResource(R.string.server_travel_summary_estimated, locationElapsed(estimated)) else null,
    ).joinToString(" · ")
    OutlinedCard(Modifier.fillMaxWidth()) {
        Column(Modifier.padding(10.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
            val caption = travelDateFormat.format(row.day)
            if (row.hasLocationData || row.erased) TextButton(onClick = { onOpen(row.day) }, contentPadding = PaddingValues(0.dp)) {
                Text(caption)
            } else Text(caption, style = MaterialTheme.typography.titleSmall)
            if (row.modes.isNotEmpty()) {
                val known = !(mode != null && mode != "UNKNOWN" && duration == 0L && unknown > 0)
                Text(stringResource(R.string.server_travel_summary_duration, if (known) locationElapsed(duration) else "—"))
            }
            if (unknown > 0 && mode != "UNKNOWN")
                Text(stringResource(R.string.server_travel_summary_unclassified, locationElapsed(unknown)), style = MaterialTheme.typography.bodySmall)
            if (evidence.isNotEmpty()) Text(evidence, style = MaterialTheme.typography.labelSmall)
        }
    }
}
