package ink.roes.lifeline

import android.database.SQLException
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.flowOn
import kotlinx.coroutines.launch

internal fun routeTime(ms: Long, start: Long, end: Long, zone: ZoneId): String {
    val local = Instant.ofEpochMilli(ms).atZone(zone)
    val formatter = if (ms in start until end) DateTimeFormatter.ofLocalizedTime(FormatStyle.SHORT)
        else DateTimeFormatter.ofLocalizedDateTime(FormatStyle.SHORT)
    val time = formatter.format(local)
    return if (zone.rules.getValidOffsets(local.toLocalDateTime()).size > 1) "$time ${local.offset}" else time
}

@Composable
internal fun PlacePanel(history: RouteHistory, places: List<NamedPlace>, start: Long, end: Long,
    zone: ZoneId, add: () -> Unit, edit: (NamedPlace) -> Unit) {
    var travel by rememberSaveable { mutableStateOf(false) }
    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceEvenly) {
        FilterChip(selected = !travel, onClick = { travel = false }, label = { Text(stringResource(R.string.place_visits)) })
        FilterChip(selected = travel, onClick = { travel = true }, label = { Text(stringResource(R.string.travel_trips)) })
    }
    if (travel) { TravelPanel(history, start, end, zone); return }
    val day by remember(start, end, history) {
        combine(history.mapFixes(start - VISIT_MARGIN_MS, end + VISIT_MARGIN_MS), history.places()) { fixes, definitions ->
            deriveVisits(fixes, definitions, start, end)
        }.flowOn(Dispatchers.Default)
    }.collectAsState(initial = null)
    fun format(ms: Long) = routeTime(ms, start, end, zone)
    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(16.dp),
        verticalArrangement = Arrangement.spacedBy(8.dp)) {
        item {
            Text(stringResource(R.string.visit_help), style = MaterialTheme.typography.bodySmall)
        }
        val result = day
        if (result != null && places.isNotEmpty()) {
            if (result.visits.isEmpty()) item { Text(stringResource(R.string.visit_empty)) }
            if (result.uncertainFixes > 0) item { Text(stringResource(R.string.visit_uncertain, result.uncertainFixes)) }
            items(result.visits) { visit ->
                OutlinedCard(Modifier.fillMaxWidth()) {
                    Column(Modifier.padding(12.dp)) {
                        Text(visit.place.name, style = MaterialTheme.typography.titleMedium)
                        Text(if (visit.first == visit.last) stringResource(R.string.visit_single, format(visit.first))
                            else stringResource(R.string.visit_span, format(visit.first), format(visit.last),
                                (visit.last - visit.first) / 60000))
                        Text(visit.arrivalAfter?.let { stringResource(R.string.visit_arrival, format(it), format(visit.first)) }
                            ?: stringResource(R.string.visit_arrival_unknown), style = MaterialTheme.typography.bodySmall)
                        Text(visit.departureBy?.let { stringResource(R.string.visit_departure, format(visit.last), format(it)) }
                            ?: stringResource(R.string.visit_departure_unknown), style = MaterialTheme.typography.bodySmall)
                    }
                }
            }
        }
        item {
            Text(stringResource(R.string.place_names), style = MaterialTheme.typography.titleMedium)
            OutlinedButton(onClick = add) { Text(stringResource(R.string.place_add)) }
        }
        items(places, key = { it.id }) { place ->
            TextButton(onClick = { edit(place) }) { Text(stringResource(R.string.place_edit_item, place.name, place.radiusMeters)) }
        }
    }
}

@Composable
internal fun PlaceEditor(history: RouteHistory, place: NamedPlace, dismiss: () -> Unit) {
    var name by rememberSaveable { mutableStateOf(place.name) }
    var radius by rememberSaveable { mutableStateOf(place.radiusMeters.toString()) }
    var removing by rememberSaveable { mutableStateOf(false) }
    var saving by remember { mutableStateOf(false) }
    var failed by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()
    val meters = radius.toIntOrNull()
    fun submit() {
        if (saving) return
        saving = true
        scope.launch {
            try {
                if (removing) history.deletePlace(place.id)
                else history.savePlace(place.copy(name = name, radiusMeters = requireNotNull(meters)))
                dismiss()
            } catch (_: SQLException) { failed = true }
            finally { saving = false }
        }
    }
    AlertDialog(onDismissRequest = { if (!saving) dismiss() },
        title = { Text(stringResource(if (removing) R.string.place_remove else R.string.place_details)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                if (removing) Text(stringResource(R.string.place_remove_detail, place.name)) else {
                    OutlinedTextField(name, { name = it }, singleLine = true, label = { Text(stringResource(R.string.place_name)) })
                    OutlinedTextField(radius, { radius = it }, singleLine = true,
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                        label = { Text(stringResource(R.string.place_radius)) })
                    if (place.name.isNotEmpty()) TextButton(onClick = { removing = true }) { Text(stringResource(R.string.place_remove)) }
                }
                if (failed) Text(stringResource(R.string.route_storage_error))
            }
        }, confirmButton = {
            TextButton(enabled = !saving && (removing || (name.isNotBlank() && meters != null && meters in 1..100000)),
                onClick = ::submit) { Text(stringResource(if (removing) R.string.place_remove else R.string.place_save)) }
        }, dismissButton = { TextButton(enabled = !saving, onClick = dismiss) { Text(stringResource(R.string.cancel)) } })
}
