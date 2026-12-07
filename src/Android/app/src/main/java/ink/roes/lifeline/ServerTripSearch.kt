package ink.roes.lifeline

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import java.time.LocalDate
import kotlinx.coroutines.launch

private val tripSources = mapOf(
    "google" to R.string.server_location_google,
    "manual" to R.string.server_location_manual_trip,
    "phone" to R.string.server_location_phone_estimate,
)
private val searchModes = locationModeOptions + mapOf(
    "VEHICLE" to R.string.server_location_travel_vehicle,
    "MIXED" to R.string.server_trip_search_mixed,
)

@Composable
internal fun ServerTripSearch(phone: PhoneConnection, day: LocalDate, onOpen: (PlaceSearchMatch) -> Unit,
    onDismiss: () -> Unit, onAccessLost: (ServerLocationState<Nothing>) -> Unit) {
    val focus = LocalFocusManager.current
    val scope = rememberCoroutineScope()
    var term by remember { mutableStateOf("") }
    var from by remember { mutableStateOf<LocalDate?>(null) }
    var to by remember { mutableStateOf<LocalDate?>(null) }
    var mode by remember { mutableStateOf<String?>(null) }
    var source by remember { mutableStateOf<String?>(null) }
    var submitted by remember { mutableStateOf<TripSearchCriteria?>(null) }
    var result by remember { mutableStateOf<ServerTripSearchPage?>(null) }
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableIntStateOf(0) }
    val canSearchName = source == null || source == "manual"

    fun search(criteria: TripSearchCriteria, cursor: String? = null) {
        if (busy) return
        focus.clearFocus()
        if (criteria.from != null && criteria.to != null && criteria.from > criteria.to) {
            error = R.string.server_location_search_dates_invalid
            return
        }
        busy = true
        error = 0
        if (cursor == null) {
            submitted = criteria
            result = null
        }
        scope.launch {
            when (val page = loadServerTripSearch(phone, criteria, cursor)) {
                is ServerLocationState.Data -> result = page.report.copy(
                    trips = (result?.trips.orEmpty() + page.report.trips).distinctBy { it.place.id },
                    truncated = result?.truncated == true || page.report.truncated,
                )
                ServerLocationState.Unpaired -> onAccessLost(ServerLocationState.Unpaired)
                ServerLocationState.Forbidden -> onAccessLost(ServerLocationState.Forbidden)
                ServerLocationState.Unsupported -> error = R.string.server_location_unsupported
                else -> error = R.string.server_location_search_failed
            }
            busy = false
        }
    }

    fun submit() = search(TripSearchCriteria(term.trim().takeIf { canSearchName }, from, to, mode, source))

    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.server_trip_search)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                if (canSearchName) OutlinedTextField(
                    value = term, onValueChange = { term = it.take(160) }, modifier = Modifier.fillMaxWidth(),
                    label = { Text(stringResource(R.string.server_trip_search_name)) },
                    singleLine = true,
                    keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
                    keyboardActions = KeyboardActions(onSearch = { submit() }),
                )
                LocationSearchDates(day, from, to, { nextFrom, nextTo -> from = nextFrom; to = nextTo })
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    SearchFilter(mode, R.string.server_trip_search_all_modes, searchModes, !busy, Modifier.weight(1f)) { mode = it }
                    SearchFilter(source, R.string.server_trip_search_all_sources, tripSources, !busy, Modifier.weight(1f)) { source = it }
                }
                if (busy) LinearProgressIndicator(Modifier.fillMaxWidth())
                if (error != 0) Text(stringResource(error), color = MaterialTheme.colorScheme.error)
                result?.let { matches ->
                    if (matches.truncated) Text(stringResource(R.string.server_trip_search_truncated), style = MaterialTheme.typography.bodySmall)
                    if (matches.trips.isEmpty()) Text(stringResource(if (matches.nextCursor == null)
                        R.string.server_trip_search_empty else R.string.server_trip_search_partial))
                    else LazyColumn(Modifier.fillMaxWidth().heightIn(max = 200.dp), verticalArrangement = Arrangement.spacedBy(5.dp)) {
                        items(matches.trips, key = { it.place.id }) { match ->
                            OutlinedCard(onClick = { onOpen(match.place) }, modifier = Modifier.fillMaxWidth()) {
                                Column(Modifier.padding(10.dp)) {
                                    val modeName = stringResource(searchModes[match.mode] ?: R.string.server_location_trip)
                                    Text(match.place.name ?: modeName, style = MaterialTheme.typography.titleSmall)
                                    Text(historyTimes(match.place.startMs, match.endMs, matches.zone, includeYear = true),
                                        style = MaterialTheme.typography.bodySmall)
                                    val details = listOfNotNull(
                                        tripSources[match.source]?.let { stringResource(it) },
                                        modeName.takeIf { match.place.name != null },
                                        if (match.corrected) stringResource(R.string.server_location_corrected) else null,
                                    )
                                    Text(details.joinToString(" · "), style = MaterialTheme.typography.labelSmall)
                                }
                            }
                        }
                    }
                    val cursor = matches.nextCursor
                    val criteria = submitted
                    if (cursor != null && criteria != null) {
                        TextButton(onClick = { search(criteria, cursor) }, enabled = !busy) {
                            Text(stringResource(if (matches.trips.isEmpty()) R.string.server_location_search_continue
                                else R.string.server_trip_search_more))
                        }
                    }
                }
            }
        },
        confirmButton = {
            Button(onClick = ::submit, enabled = !busy) { Text(stringResource(R.string.server_location_search_submit)) }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) } },
    )
}

@Composable
internal fun SearchFilter(value: String?, all: Int, options: Map<String, Int>, enabled: Boolean, modifier: Modifier,
    change: (String?) -> Unit) {
    var expanded by remember { mutableStateOf(false) }
    Box(modifier) {
        OutlinedButton(onClick = { expanded = true }, enabled = enabled, modifier = Modifier.fillMaxWidth(),
            contentPadding = PaddingValues(horizontal = 8.dp, vertical = 6.dp)) {
            Text(stringResource(options[value] ?: all), maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        DropdownMenu(expanded, onDismissRequest = { expanded = false }) {
            DropdownMenuItem(text = { Text(stringResource(all)) }, onClick = { change(null); expanded = false })
            options.forEach { (key, label) ->
                DropdownMenuItem(text = { Text(stringResource(label)) }, onClick = { change(key); expanded = false })
            }
        }
    }
}
