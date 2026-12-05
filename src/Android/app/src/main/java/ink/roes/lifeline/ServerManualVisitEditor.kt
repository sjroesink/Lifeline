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
internal fun ServerManualVisitEditor(phone: PhoneConnection, day: LocalDate, zone: ZoneId, item: HistoryItem?,
    items: List<HistoryItem>, region: File?, onDismiss: () -> Unit, onSaved: (String, LocalDate) -> Unit,
    onErased: () -> Unit) {
    val version = item?.manualVersion
    val idText = rememberSaveable { version?.id?.toString() ?: UUID.randomUUID().toString() }
    val scope = rememberCoroutineScope()
    val now = remember { ZonedDateTime.now(zone) }
    val initialArrival = remember {
        item?.let { Instant.ofEpochMilli(it.displayStart).atZone(zone) } ?: now.with(day)
    }
    var name by rememberSaveable { mutableStateOf(item?.name.orEmpty()) }
    var hasDeparture by rememberSaveable { mutableStateOf(item != null && item.displayEnd > item.displayStart) }
    var arrival by remember { mutableStateOf<Long?>(null) }
    var departure by remember { mutableStateOf<Long?>(null) }
    val startPin = item?.displayPaths?.singleOrNull()?.singleOrNull()
    var latitude by rememberSaveable { mutableStateOf(startPin?.latitude) }
    var longitude by rememberSaveable { mutableStateOf(startPin?.longitude) }
    val pin = latitude?.let { lat -> longitude?.let { lon -> HistoryCoordinate(lat, lon) } }
    var picking by remember { mutableStateOf(false) }
    var confirmErase by remember { mutableStateOf(false) }
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableIntStateOf(0) }
    val title = stringResource(if (version == null) R.string.server_location_manual_add else R.string.server_location_manual_edit)

    fun message(state: ServerLocationState<*>, failure: Int) = when (state) {
        is ServerLocationState.Data -> 0
        ServerLocationState.Unpaired, ServerLocationState.Forbidden -> R.string.server_location_manual_forbidden
        ServerLocationState.Conflict, ServerLocationState.Unsupported -> R.string.server_location_manual_conflict
        else -> failure
    }

    val first = arrival
    val last = if (hasDeparture) departure else first
    val ordered = first != null && first >= 0 && last != null && last >= first && last < 253370764800000L
    AlertDialog(
        onDismissRequest = { if (!busy && !picking && !confirmErase) onDismiss() },
        title = { Text(title) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedTextField(
                    value = name, onValueChange = { name = it.take(160) }, singleLine = true,
                    label = { Text(stringResource(R.string.server_location_search_name)) },
                )
                Text(stringResource(R.string.server_location_arrival_time))
                val nextArrival = momentMillis(JournalMoment(initialArrival), item?.displayStart)
                FilterChip(selected = hasDeparture, onClick = { hasDeparture = !hasDeparture },
                    label = { Text(stringResource(R.string.server_location_departure_time)) })
                val nextDeparture = if (hasDeparture) {
                    val default = item?.displayEnd ?: nextArrival ?: initialArrival.toInstant().toEpochMilli()
                    momentMillis(JournalMoment(Instant.ofEpochMilli(default).atZone(zone)), item?.displayEnd)
                } else null
                SideEffect { arrival = nextArrival; departure = nextDeparture }
                if (first != null && last != null && !ordered)
                    Text(stringResource(R.string.server_location_manual_time_invalid), color = MaterialTheme.colorScheme.error)
                OutlinedButton(onClick = { picking = true }, enabled = !busy) {
                    Text(stringResource(R.string.server_location_manual_pick_pin))
                }
                if (pin != null) Text(stringResource(R.string.server_location_manual_pin, pin.latitude, pin.longitude))
                if (version != null) TextButton(onClick = { confirmErase = true }, enabled = !busy) {
                    Text(stringResource(R.string.server_location_manual_erase))
                }
                if (error != 0) Text(stringResource(error), color = MaterialTheme.colorScheme.error)
            }
        },
        confirmButton = {
            Button(enabled = ordered && name.isNotBlank() && pin != null && !busy, onClick = {
                if (busy || first == null || last == null || pin == null) return@Button
                error = 0
                busy = true
                val place = name.trim()
                scope.launch {
                    val response = saveServerManualVisit(phone, UUID.fromString(idText), version?.revision, place, first, last, pin)
                    if (response is ServerLocationState.Data) {
                        val startDay = Instant.ofEpochMilli(first).atZone(zone).toLocalDate()
                        val endDay = Instant.ofEpochMilli(maxOf(first, last - 1)).atZone(zone).toLocalDate()
                        onSaved(response.report.focus, day.takeIf { it in startDay..endDay } ?: startDay)
                    } else error = message(response, R.string.server_location_manual_save_failed)
                    busy = false
                }
            }) { Text(stringResource(R.string.server_location_manual_save)) }
        },
        dismissButton = { TextButton(onClick = onDismiss, enabled = !busy) { Text(stringResource(R.string.cancel)) } },
    )

    if (picking) {
        var map by remember { mutableStateOf<RouteMapView?>(null) }
        val focus = "draft"
        val markers = remember(items, pin) {
            if (pin == null) items else items + HistoryItem(focus, HistoryKind.MANUAL_VISIT, 0, 0, listOf(listOf(pin)))
        }
        AlertDialog(
            onDismissRequest = { picking = false },
            title = { Text(stringResource(R.string.server_location_manual_pick_pin)) },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text(stringResource(R.string.server_location_position_guide))
                    VisitPinMap(markers, focus.takeIf { pin != null }, region) { map = it }
                }
            },
            confirmButton = {
                Button(enabled = map != null, onClick = {
                    map?.model?.mapViewPosition?.center?.let {
                        latitude = it.latitude
                        longitude = it.longitude
                        picking = false
                    }
                }) { Text(stringResource(R.string.server_location_save_position)) }
            },
            dismissButton = { TextButton(onClick = { picking = false }) { Text(stringResource(R.string.cancel)) } },
        )
    }
    if (confirmErase && version != null) {
        AlertDialog(
            onDismissRequest = { if (!busy) confirmErase = false },
            title = { Text(stringResource(R.string.server_location_manual_erase)) },
            text = { Text(stringResource(R.string.server_location_manual_erase_confirm)) },
            confirmButton = {
                Button(enabled = !busy, onClick = {
                    if (busy) return@Button
                    error = 0
                    busy = true
                    scope.launch {
                        val response = eraseServerManualVisit(phone, version)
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

private fun momentMillis(value: String?, original: Long?): Long? {
    val edited = value?.let { Instant.parse(it).toEpochMilli() } ?: return null
    return original?.takeIf { it / 60_000 == edited / 60_000 } ?: edited
}
