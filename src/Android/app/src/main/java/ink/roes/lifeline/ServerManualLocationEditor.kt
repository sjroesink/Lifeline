package ink.roes.lifeline

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import java.io.File
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import java.time.ZonedDateTime
import java.util.UUID
import kotlinx.coroutines.launch

@Composable
internal fun ServerManualLocationEditor(phone: PhoneConnection, day: LocalDate, zone: ZoneId, kind: ManualLocationKind, item: HistoryItem?,
    items: List<HistoryItem>, region: File?, onDismiss: () -> Unit, onSaved: (String, LocalDate) -> Unit,
    onErased: () -> Unit) {
    val trip = kind == ManualLocationKind.TRIP
    val version = item?.manualVersion
    val idText = rememberSaveable { version?.id?.toString() ?: UUID.randomUUID().toString() }
    val scope = rememberCoroutineScope()
    val now = remember { ZonedDateTime.now(zone) }
    val initialStart = remember {
        item?.let { Instant.ofEpochMilli(it.displayStart).atZone(zone) } ?: now.with(day)
    }
    val initialTripEnd = remember {
        item?.let { Instant.ofEpochMilli(it.displayEnd).atZone(zone) } ?: initialStart.plusHours(1)
    }
    var name by rememberSaveable { mutableStateOf(item?.name.orEmpty()) }
    var mode by rememberSaveable { mutableStateOf(item?.category) }
    var hasDeparture by rememberSaveable { mutableStateOf(trip || (item != null && item.displayEnd > item.displayStart)) }
    var start by remember { mutableStateOf<Long?>(null) }
    var end by remember { mutableStateOf<Long?>(null) }
    val startPin = item?.displayPaths?.firstOrNull()?.singleOrNull()
    val initialEndPin = if (trip) item?.displayPaths?.getOrNull(1)?.singleOrNull() else null
    var latitude by rememberSaveable { mutableStateOf(startPin?.latitude) }
    var longitude by rememberSaveable { mutableStateOf(startPin?.longitude) }
    var endLatitude by rememberSaveable { mutableStateOf(initialEndPin?.latitude) }
    var endLongitude by rememberSaveable { mutableStateOf(initialEndPin?.longitude) }
    val pin = latitude?.let { lat -> longitude?.let { lon -> HistoryCoordinate(lat, lon) } }
    val endPin = endLatitude?.let { lat -> endLongitude?.let { lon -> HistoryCoordinate(lat, lon) } }
    var picking by remember { mutableStateOf<ManualEndpoint?>(null) }
    var confirmErase by remember { mutableStateOf(false) }
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableIntStateOf(0) }
    val title = when {
        trip && version == null -> R.string.server_location_manual_trip_add
        trip -> R.string.server_location_manual_trip_edit
        version == null -> R.string.server_location_manual_add
        else -> R.string.server_location_manual_edit
    }
    val eraseLabel = if (trip) R.string.server_location_manual_trip_erase else R.string.server_location_manual_erase

    fun message(state: ServerLocationState<*>, failure: Int) = when (state) {
        is ServerLocationState.Data -> 0
        ServerLocationState.Unpaired, ServerLocationState.Forbidden ->
            if (trip) R.string.server_location_manual_trip_forbidden else R.string.server_location_manual_forbidden
        ServerLocationState.Conflict, ServerLocationState.Unsupported ->
            if (trip) R.string.server_location_manual_trip_conflict else R.string.server_location_manual_conflict
        else -> failure
    }

    val first = start
    val last = if (hasDeparture) end else first
    val ordered = first != null && first >= 0 && last != null && last >= first && (!trip || last > first) && last < 253370764800000L
    AlertDialog(
        onDismissRequest = { if (!busy && picking == null && !confirmErase) onDismiss() },
        title = { Text(stringResource(title)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedTextField(
                    value = name, onValueChange = { name = it.take(160) }, singleLine = true,
                    label = { Text(stringResource(if (trip) R.string.server_location_manual_trip_name else R.string.server_location_search_name)) },
                )
                Text(stringResource(if (trip) R.string.server_location_departure_time else R.string.server_location_arrival_time))
                val nextStart = momentMillis(JournalMoment(initialStart), item?.displayStart)
                val nextEnd = if (trip) {
                    Text(stringResource(R.string.server_location_arrival_time))
                    momentMillis(JournalMoment(initialTripEnd), item?.displayEnd)
                } else {
                    FilterChip(selected = hasDeparture, onClick = { hasDeparture = !hasDeparture },
                        label = { Text(stringResource(R.string.server_location_departure_time)) })
                    if (hasDeparture) {
                        val default = item?.displayEnd ?: nextStart ?: initialStart.toInstant().toEpochMilli()
                        momentMillis(JournalMoment(Instant.ofEpochMilli(default).atZone(zone)), item?.displayEnd)
                    } else null
                }
                SideEffect { start = nextStart; end = nextEnd }
                if (first != null && last != null && !ordered)
                    Text(stringResource(if (trip) R.string.server_location_manual_trip_time_invalid else R.string.server_location_manual_time_invalid),
                        color = MaterialTheme.colorScheme.error)
                if (trip) ManualTripMode(mode, !busy) { mode = it }
                OutlinedButton(onClick = { picking = ManualEndpoint.START }, enabled = !busy) {
                    Text(stringResource(if (trip) R.string.server_location_manual_trip_pick_start else R.string.server_location_manual_pick_pin))
                }
                if (pin != null) Text(stringResource(R.string.server_location_manual_pin, pin.latitude, pin.longitude))
                if (trip) {
                    OutlinedButton(onClick = { picking = ManualEndpoint.END }, enabled = !busy) {
                        Text(stringResource(R.string.server_location_manual_trip_pick_end))
                    }
                    if (endPin != null)
                        Text(stringResource(R.string.server_location_manual_pin, endPin.latitude, endPin.longitude))
                }
                if (version != null) TextButton(onClick = { confirmErase = true }, enabled = !busy) {
                    Text(stringResource(eraseLabel))
                }
                if (error != 0) Text(stringResource(error), color = MaterialTheme.colorScheme.error)
            }
        },
        confirmButton = {
            Button(enabled = ordered && name.isNotBlank() && pin != null && (!trip || endPin != null) && !busy, onClick = {
                if (busy || first == null || last == null || pin == null || (trip && endPin == null)) return@Button
                error = 0
                busy = true
                val place = name.trim()
                scope.launch {
                    val response = saveServerManualLocation(phone, kind, UUID.fromString(idText), version?.revision,
                        place, first, last, pin, endPin, mode)
                    if (response is ServerLocationState.Data) {
                        val startDay = Instant.ofEpochMilli(first).atZone(zone).toLocalDate()
                        val endDay = Instant.ofEpochMilli(maxOf(first, last - 1)).atZone(zone).toLocalDate()
                        onSaved(response.report.focus, day.takeIf { it in startDay..endDay } ?: startDay)
                    } else error = message(response, R.string.server_location_manual_save_failed)
                    busy = false
                }
            }) { Text(stringResource(if (trip) R.string.server_location_manual_trip_save else R.string.server_location_manual_save)) }
        },
        dismissButton = { TextButton(onClick = onDismiss, enabled = !busy) { Text(stringResource(R.string.cancel)) } },
    )

    val endpoint = picking
    if (endpoint != null) {
        var map by remember { mutableStateOf<RouteMapView?>(null) }
        var osmCenter by remember { mutableStateOf<HistoryCoordinate?>(null) }
        val focus = "draft"
        val selectedPin = if (endpoint == ManualEndpoint.END) endPin else pin
        val markers = remember(items, selectedPin, kind) {
            if (selectedPin == null) items else items + HistoryItem(focus, kind.itemKind, 0, 0, listOf(listOf(selectedPin)))
        }
        val pickLabel = when {
            !trip -> R.string.server_location_manual_pick_pin
            endpoint == ManualEndpoint.START -> R.string.server_location_manual_trip_pick_start
            else -> R.string.server_location_manual_trip_pick_end
        }
        AlertDialog(
            onDismissRequest = { picking = null },
            title = { Text(stringResource(pickLabel)) },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text(stringResource(R.string.server_location_position_guide))
                    VisitPinMap(markers, focus.takeIf { selectedPin != null }, region,
                        initialPosition = if (selectedPin == null) pin else null) { map = it }
                    if (!trip && region != null) OutlinedButton(enabled = map != null, onClick = {
                        map?.model?.mapViewPosition?.center?.let {
                            osmCenter = HistoryCoordinate(it.latitude, it.longitude)
                        }
                    }) { Text(stringResource(R.string.server_location_osm_search)) }
                }
            },
            confirmButton = {
                Button(enabled = map != null, onClick = {
                    map?.model?.mapViewPosition?.center?.let {
                        if (endpoint == ManualEndpoint.START) {
                            latitude = it.latitude
                            longitude = it.longitude
                        } else {
                            endLatitude = it.latitude
                            endLongitude = it.longitude
                        }
                        picking = null
                    }
                }) { Text(stringResource(R.string.server_location_save_position)) }
            },
            dismissButton = { TextButton(onClick = { picking = null }) { Text(stringResource(R.string.cancel)) } },
        )
        val center = osmCenter
        if (region != null && center != null) OsmPlaceSuggestionsDialog(rememberOsmPlaceSearch(region, center), manual = true,
            onDismiss = { osmCenter = null }, choose = { place ->
                name = place.name
                latitude = place.position.latitude
                longitude = place.position.longitude
                error = 0
                picking = null
            })
    }
    if (confirmErase && version != null) {
        AlertDialog(
            onDismissRequest = { if (!busy) confirmErase = false },
            title = { Text(stringResource(eraseLabel)) },
            text = { Text(stringResource(if (trip) R.string.server_location_manual_trip_erase_confirm else R.string.server_location_manual_erase_confirm)) },
            confirmButton = {
                Button(enabled = !busy, onClick = {
                    if (busy) return@Button
                    error = 0
                    busy = true
                    scope.launch {
                        val response = eraseServerManualLocation(phone, version)
                        if (response is ServerLocationState.Data) onErased()
                        else error = message(response, R.string.server_location_manual_erase_failed)
                        confirmErase = false
                        busy = false
                    }
                }) { Text(stringResource(R.string.server_location_manual_erase_now)) }
            },
            dismissButton = { TextButton(onClick = { confirmErase = false }, enabled = !busy) {
                Text(stringResource(R.string.cancel))
            } },
        )
    }
}

private enum class ManualEndpoint { START, END }

@Composable
private fun ManualTripMode(mode: String?, enabled: Boolean, change: (String?) -> Unit) {
    var expanded by remember { mutableStateOf(false) }
    Text(stringResource(R.string.server_location_manual_trip_mode))
    val unspecified = stringResource(R.string.server_location_manual_trip_mode_unspecified)
    Box {
        OutlinedButton(onClick = { expanded = true }, enabled = enabled) {
            Text(locationModeOptions[mode]?.let { stringResource(it) } ?: unspecified)
        }
        DropdownMenu(expanded, onDismissRequest = { expanded = false }) {
            DropdownMenuItem(text = { Text(unspecified) }, onClick = { change(null); expanded = false })
            locationModeOptions.forEach { (value, label) ->
                DropdownMenuItem(text = { Text(stringResource(label)) }, onClick = { change(value); expanded = false })
            }
        }
    }
}

private fun momentMillis(value: String?, original: Long?): Long? {
    val edited = value?.let { Instant.parse(it).toEpochMilli() } ?: return null
    return original?.takeIf { it / 60_000 == edited / 60_000 } ?: edited
}
