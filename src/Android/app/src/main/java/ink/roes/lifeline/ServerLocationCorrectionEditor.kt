package ink.roes.lifeline

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import kotlinx.coroutines.launch

internal val locationModeOptions = mapOf(
    "WALKING" to R.string.travel_walk,
    "RUNNING" to R.string.server_location_running,
    "CYCLING" to R.string.travel_cycle,
    "IN_PASSENGER_VEHICLE" to R.string.travel_car,
    "IN_BUS" to R.string.server_location_bus,
    "IN_TRAIN" to R.string.travel_train,
    "IN_SUBWAY" to R.string.server_location_subway,
    "IN_TRAM" to R.string.server_location_tram,
    "IN_FERRY" to R.string.server_location_ferry,
    "FLYING" to R.string.server_location_flight,
    "UNKNOWN" to R.string.server_location_trip,
)

@Composable
internal fun ServerLocationCorrectionEditor(phone: PhoneConnection, day: LocalDate, zone: ZoneId, item: HistoryItem,
    onDismiss: () -> Unit, onSaved: (String, LocalDate) -> Unit) {
    val scope = rememberCoroutineScope()
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableIntStateOf(0) }
    val currentMode = item.tripMode?.mode ?: item.category ?: item.travelEstimate?.mode
    var mode by remember { mutableStateOf(currentMode?.takeIf(locationModeOptions::containsKey)) }
    var expanded by remember { mutableStateOf(false) }
    var arrival by remember { mutableStateOf<Long?>(item.displayStart) }
    var departure by remember { mutableStateOf<Long?>(item.displayEnd) }

    fun save(reset: Boolean, start: Long?, end: Long?) {
        if (busy) return
        busy = true
        error = 0
        scope.launch {
            val result = if (item.visitId != null) {
                val response = saveServerVisitTime(phone, day, item.visitId, start.takeUnless { reset },
                    end.takeUnless { reset }, item.visitName?.revision)
                if (response is ServerLocationState.Data) {
                    val first = response.report.arrivalMs ?: item.startMs
                    val last = response.report.departureMs ?: item.endMs
                    val firstDay = Instant.ofEpochMilli(first).atZone(zone).toLocalDate()
                    val lastDay = Instant.ofEpochMilli(maxOf(first, last - 1)).atZone(zone).toLocalDate()
                    val nextDay = day.takeIf { it in firstDay..lastDay } ?: firstDay
                    onSaved(if (item.kind == HistoryKind.VISIT) item.visitId else response.report.id, nextDay)
                }
                response
            } else {
                val response = saveServerTripMode(phone, day, requireNotNull(item.tripId), mode.takeUnless { reset },
                    item.tripMode?.revision)
                if (response is ServerLocationState.Data) onSaved(item.tripId, day)
                response
            }
            error = when (result) {
                is ServerLocationState.Data -> 0
                ServerLocationState.Conflict, ServerLocationState.Unsupported -> R.string.server_location_correction_stale
                ServerLocationState.Forbidden -> R.string.server_location_correction_forbidden
                else -> R.string.server_location_correction_failed
            }
            busy = false
        }
    }

    AlertDialog(
        onDismissRequest = { if (!busy) onDismiss() },
        title = { Text(stringResource(if (item.visitId != null) R.string.server_location_edit_times else R.string.server_location_edit_mode)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                if (item.visitId != null) {
                    Text(stringResource(R.string.server_location_arrival_time))
                    val nextArrival = JournalMoment(Instant.ofEpochMilli(item.displayStart).atZone(zone))
                        ?.let { Instant.parse(it).toEpochMilli() }
                    Text(stringResource(R.string.server_location_departure_time))
                    val nextDeparture = JournalMoment(Instant.ofEpochMilli(item.displayEnd).atZone(zone))
                        ?.let { Instant.parse(it).toEpochMilli() }
                    SideEffect { arrival = nextArrival; departure = nextDeparture }
                } else {
                    Box {
                        OutlinedButton(onClick = { expanded = true }, modifier = Modifier.fillMaxWidth()) {
                            Text(stringResource(locationModeOptions[mode] ?: R.string.server_location_choose_mode))
                        }
                        DropdownMenu(expanded = expanded, onDismissRequest = { expanded = false }) {
                            locationModeOptions.forEach { (value, label) ->
                                DropdownMenuItem(text = { Text(stringResource(label)) },
                                    onClick = { mode = value; expanded = false })
                            }
                        }
                    }
                }
                if (item.visitName?.arrivalMs != null || item.tripMode?.mode != null)
                    TextButton(onClick = { save(true, null, null) }, enabled = !busy) {
                        Text(stringResource(R.string.server_location_correction_reset))
                    }
                if (error != 0) Text(stringResource(error), color = MaterialTheme.colorScheme.error)
            }
        },
        confirmButton = {
            val first = arrival
            val last = departure
            val valid = if (item.visitId == null) mode != null else first != null && last != null && last >= first
            Button(onClick = { save(false, first, last) }, enabled = valid && !busy) {
                Text(stringResource(R.string.server_location_correction_save))
            }
        },
        dismissButton = { TextButton(onClick = onDismiss, enabled = !busy) { Text(stringResource(R.string.cancel)) } },
    )
}
