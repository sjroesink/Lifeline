package ink.roes.lifeline

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale

private val minimumVisitMapDay = LocalDate.of(1970, 1, 1)

@Composable
internal fun ServerVisitMap(phone: PhoneConnection, day: LocalDate, region: OfflineRegion, trackOnly: Boolean, showCredit: () -> Unit,
    onOpen: (PlaceSearchMatch) -> Unit, onDismiss: () -> Unit, onAccessLost: (ServerLocationState<Nothing>) -> Unit) {
    val defaultStart = maxOf(minimumVisitMapDay, day.minusDays(6))
    var from by remember { mutableStateOf(defaultStart) }
    var to by remember { mutableStateOf(day) }
    var query by remember { mutableStateOf(from to to) }
    var attempt by remember { mutableIntStateOf(0) }
    var state by remember { mutableStateOf<ServerLocationState<VisitMapReport>>(ServerLocationState.Loading) }
    val valid = from >= minimumVisitMapDay && to.year <= 9998 && to.toEpochDay() - from.toEpochDay() in 0L..30L
    LaunchedEffect(query, attempt) {
        state = ServerLocationState.Loading
        state = loadVisitMap(phone, query.first, query.second)
        when (state) {
            ServerLocationState.Unpaired -> onAccessLost(ServerLocationState.Unpaired)
            ServerLocationState.Forbidden -> onAccessLost(ServerLocationState.Forbidden)
            else -> Unit
        }
    }
    Dialog(onDismissRequest = onDismiss, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Surface(Modifier.fillMaxSize()) {
            Column(Modifier.fillMaxSize().padding(16.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    Text(stringResource(R.string.server_visit_map), modifier = Modifier.weight(1f), style = MaterialTheme.typography.titleLarge)
                    TextButton(onClick = onDismiss) { Text(stringResource(R.string.map_done)) }
                }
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
                        VisitMapContent(current.report, region, trackOnly, showCredit, onOpen)
                    }
                    else -> Text(stringResource(R.string.server_location_place_summary_failed))
                }
            }
        }
    }
}

@Composable
private fun ColumnScope.VisitMapContent(report: VisitMapReport, region: OfflineRegion, trackOnly: Boolean, showCredit: () -> Unit,
    onOpen: (PlaceSearchMatch) -> Unit) {
    var selected by remember(report) { mutableStateOf<String?>(null) }
    var focus by remember(report) { mutableStateOf<String?>(null) }
    var fit by remember(report) { mutableIntStateOf(0) }
    val plotted = remember(report) {
        report.pins.map { pin ->
            val latest = pin.visits.first()
            HistoryItem(pin.id, HistoryKind.VISIT, latest.startMs, latest.endMs ?: latest.startMs,
                listOf(listOf(pin.coordinate)), name = latest.name)
        }
    }
    val visits = report.pins.sumOf { it.visits.size } + report.unmapped.size
    val active = report.pins.firstOrNull { it.id == selected }
    Text(stringResource(R.string.server_visit_map_coverage, visits, report.daysWithData, report.erasedDays, report.zone.id),
        style = MaterialTheme.typography.bodySmall)
    if (report.truncated) Text(stringResource(R.string.server_visit_map_truncated), style = MaterialTheme.typography.bodySmall)
    if (visits == 0) Text(stringResource(R.string.server_visit_map_empty))
    if (plotted.isNotEmpty()) {
        val withRegion = region.installed && !trackOnly
        val description = stringResource(R.string.server_visit_map_pins)
        var unreadable by remember(withRegion, region.generation) { mutableStateOf(false) }
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
            if (withRegion && !unreadable) TextButton(onClick = showCredit) {
                Text(stringResource(R.string.map_credit), style = MaterialTheme.typography.labelSmall)
            } else Text(stringResource(if (unreadable) R.string.map_invalid else R.string.map_track_only),
                style = MaterialTheme.typography.labelSmall)
            TextButton(onClick = { focus = null; fit++ }) { Text(stringResource(R.string.server_location_fit)) }
        }
        key(withRegion, region.generation) {
            AndroidView(
                factory = { context -> RouteMapView(context, region.file.takeIf { withRegion }).also {
                    unreadable = it.unreadableRegion
                    it.contentDescription = description
                } },
                modifier = Modifier.fillMaxWidth().weight(1.15f).clipToBounds(),
                onRelease = { it.destroyAll() },
                update = { it.displayHistory(plotted, selected, focus, fit) { id -> selected = id; focus = null } },
            )
        }
    }
    if (active != null) {
        TextButton(onClick = { selected = null; focus = null }) { Text(stringResource(R.string.server_visit_map_choose_pin)) }
        LazyColumn(Modifier.fillMaxWidth().weight(1f), verticalArrangement = Arrangement.spacedBy(6.dp)) {
            items(active.visits, key = { it.id }) { visit -> VisitMapEntryCard(visit, report.zone, onOpen) }
        }
    } else if (visits > 0) {
        LazyColumn(Modifier.fillMaxWidth().weight(1f), verticalArrangement = Arrangement.spacedBy(6.dp)) {
            items(report.pins, key = { it.id }) { pin ->
                val latest = pin.visits.first()
                OutlinedCard(onClick = { selected = pin.id; focus = pin.id; fit++ }, modifier = Modifier.fillMaxWidth()) {
                    Column(Modifier.padding(10.dp)) {
                        Text(pin.visits.firstNotNullOfOrNull { it.name } ?: stringResource(R.string.server_visit_map_unnamed))
                        Text(pluralStringResource(R.plurals.server_visit_map_count, pin.visits.size, pin.visits.size) +
                            " · " + visitMapTime(latest, report.zone), style = MaterialTheme.typography.bodySmall)
                    }
                }
            }
            if (report.unmapped.isNotEmpty()) item {
                Text(stringResource(R.string.server_visit_map_unmapped, report.unmapped.size), style = MaterialTheme.typography.titleSmall)
            }
            items(report.unmapped, key = { it.id }) { visit -> VisitMapEntryCard(visit, report.zone, onOpen) }
        }
    }
}

@Composable
private fun VisitMapEntryCard(visit: VisitMapEntry, zone: ZoneId, onOpen: (PlaceSearchMatch) -> Unit) {
    val name = visit.name ?: stringResource(R.string.server_visit_map_unnamed)
    val source = stringResource(when (visit.source) {
        "google" -> R.string.server_location_google
        "phone" -> R.string.server_location_phone_estimate
        "manual" -> R.string.server_location_manual_visit
        "matched" -> R.string.server_visit_map_matched
        else -> R.string.server_visit_map
    })
    OutlinedCard(onClick = { onOpen(PlaceSearchMatch(visit.id, visit.name, visit.day, visit.startMs)) }, modifier = Modifier.fillMaxWidth()) {
        Column(Modifier.padding(10.dp)) {
            Text(name, style = MaterialTheme.typography.titleSmall)
            Text(visitMapTime(visit, zone) + " · " + source, style = MaterialTheme.typography.bodySmall)
        }
    }
}

private fun visitMapTime(visit: VisitMapEntry, zone: ZoneId): String =
    DateTimeFormatter.ofPattern("d MMM uuuu HH:mm 'UTC'xxx", Locale.forLanguageTag("nl")).withZone(zone)
        .format(Instant.ofEpochMilli(visit.startMs))
