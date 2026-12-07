package ink.roes.lifeline

import android.app.DatePickerDialog
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.unit.dp
import java.io.File
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import kotlinx.coroutines.launch

private data class PlaceCriteria(val term: String?, val from: LocalDate?, val to: LocalDate?, val near: HistoryCoordinate?,
    val radius: Int?, val savedPlace: String?)

internal data class PlaceSearchMap(val items: List<HistoryItem>, val region: File?, val supportsRadius: Boolean)

private val radiusLabels = mapOf(100 to R.string.server_location_search_radius_100,
    500 to R.string.server_location_search_radius_500, 1000 to R.string.server_location_search_radius_1000,
    5000 to R.string.server_location_search_radius_5000)

@Composable
internal fun ServerPlaceSearch(phone: PhoneConnection, day: LocalDate, selectedPin: HistoryCoordinate?, map: PlaceSearchMap?,
    hasSavedPlaces: Boolean, hasSavedPlaceSummary: Boolean,
    onOpen: (PlaceSearchMatch) -> Unit,
    onDismiss: () -> Unit, onAccessLost: (ServerLocationState<Nothing>) -> Unit) {
    val focus = LocalFocusManager.current
    val scope = rememberCoroutineScope()
    var term by remember { mutableStateOf("") }
    var usePin by remember { mutableStateOf(false) }
    var pickedPoint by remember { mutableStateOf<HistoryCoordinate?>(null) }
    var picking by remember { mutableStateOf(false) }
    var radius by remember { mutableIntStateOf(100) }
    var choosingRadius by remember { mutableStateOf(false) }
    var choosingPlace by remember { mutableStateOf(false) }
    var savedPlace by remember { mutableStateOf<SavedLocationPlace?>(null) }
    var showingSummary by remember { mutableStateOf(false) }
    val pin = pickedPoint ?: selectedPin
    val near = pin.takeIf { usePin && savedPlace == null }
    var from by remember { mutableStateOf<LocalDate?>(null) }
    var to by remember { mutableStateOf<LocalDate?>(null) }
    var submitted by remember { mutableStateOf<PlaceCriteria?>(null) }
    var result by remember { mutableStateOf<PlaceSearchPage?>(null) }
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableIntStateOf(0) }
    val clock = remember(result?.zone) {
        DateTimeFormatter.ofLocalizedDateTime(FormatStyle.SHORT).withZone(result?.zone ?: ZoneId.systemDefault())
    }

    fun search(criteria: PlaceCriteria, cursor: String? = null) {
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
            when (val page = loadServerPlaceSearch(phone, criteria.term, criteria.from, criteria.to, cursor, criteria.near,
                criteria.radius, criteria.savedPlace)) {
                is ServerLocationState.Data -> result = page.report.copy(
                    visits = result?.visits.orEmpty() + page.report.visits,
                )
                ServerLocationState.Unpaired -> onAccessLost(ServerLocationState.Unpaired)
                ServerLocationState.Forbidden -> onAccessLost(ServerLocationState.Forbidden)
                ServerLocationState.Unsupported -> error = R.string.server_location_unsupported
                else -> error = R.string.server_location_search_failed
            }
            busy = false
        }
    }

    fun submit() {
        if (savedPlace == null && near == null && term.isBlank()) return
        search(PlaceCriteria(term.trim().takeIf { near == null && savedPlace == null }, from, to, near,
            radius.takeIf { near != null && map?.supportsRadius == true }, savedPlace?.id))
    }

    if (choosingPlace) {
        SavedPlacesDialog(phone, onDismiss = { choosingPlace = false }, onAccessLost = onAccessLost, onChoose = { place ->
            savedPlace = place
            result = null
            error = 0
            choosingPlace = false
        })
        return
    }

    if (picking && map != null) {
        PlaceSearchPinDialog(map, pin, onDismiss = { picking = false }, onChoose = { point ->
            pickedPoint = point
            usePin = true
            picking = false
        })
        return
    }

    val activePlace = savedPlace
    if (showingSummary && activePlace != null) {
        ServerSavedPlaceSummary(phone, activePlace, day, onOpen, onDismiss = { showingSummary = false }, onAccessLost = onAccessLost)
        return
    }

    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.server_location_search)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                if (hasSavedPlaces) TextButton(onClick = { focus.clearFocus(); choosingPlace = true }, enabled = !busy) {
                    Text(stringResource(R.string.server_location_saved_places))
                }
                savedPlace?.let { place ->
                    Text(place.name, style = MaterialTheme.typography.titleSmall)
                    place.radiusMeters?.let { meters ->
                        Text(stringResource(R.string.server_location_saved_place_radius_value, meters),
                            style = MaterialTheme.typography.bodySmall)
                    }
                    TextButton(onClick = { savedPlace = null; result = null; error = 0 }, enabled = !busy) {
                        Text(stringResource(R.string.server_location_saved_place_clear))
                    }
                    TextButton(onClick = { onOpen(PlaceSearchMatch(place.visitId, place.name, place.day, 0)) }) {
                        Text(stringResource(R.string.server_location_saved_place_origin))
                    }
                    if (hasSavedPlaceSummary) TextButton(onClick = { focus.clearFocus(); showingSummary = true }, enabled = !busy) {
                        Text(stringResource(R.string.server_location_place_summary))
                    }
                }
                if (savedPlace == null && map != null) TextButton(onClick = { focus.clearFocus(); picking = true }, enabled = !busy) {
                    Text(stringResource(if (pickedPoint == null) R.string.server_location_search_pick_on_map
                        else R.string.server_location_search_change_map_point))
                }
                if (savedPlace == null && pin != null) Row(Modifier.fillMaxWidth().toggleable(usePin, enabled = !busy, role = Role.Checkbox,
                    onValueChange = { usePin = it }).padding(vertical = 6.dp),
                    horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                    Checkbox(usePin, onCheckedChange = null, enabled = !busy)
                    Text(stringResource(if (pickedPoint == null) R.string.server_location_search_near_pin
                        else R.string.server_location_search_near_map_point))
                }
                if (savedPlace == null && near == null) OutlinedTextField(
                    value = term, onValueChange = { term = it.take(160) }, modifier = Modifier.fillMaxWidth(),
                    label = { Text(stringResource(R.string.server_location_search_name)) },
                    singleLine = true,
                    keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
                    keyboardActions = KeyboardActions(onSearch = { submit() }),
                )
                LocationSearchDates(day, from, to) { nextFrom, nextTo -> from = nextFrom; to = nextTo }
                if (near != null && map?.supportsRadius == true) Box {
                    TextButton(onClick = { choosingRadius = true }, enabled = !busy) {
                        Text(stringResource(R.string.server_location_search_radius, stringResource(radiusLabels.getValue(radius))))
                    }
                    DropdownMenu(expanded = choosingRadius, onDismissRequest = { choosingRadius = false }) {
                        radiusLabels.forEach { (meters, label) ->
                            DropdownMenuItem(text = { Text(stringResource(label)) }, onClick = {
                                radius = meters
                                choosingRadius = false
                            })
                        }
                    }
                }
                Text(when {
                    savedPlace != null -> stringResource(R.string.server_location_saved_place_hint)
                    near == null -> stringResource(R.string.server_location_recognized_search_hint)
                    else -> stringResource(R.string.server_location_search_near_pin_hint, radius)
                }, style = MaterialTheme.typography.bodySmall)
                if (busy) LinearProgressIndicator(Modifier.fillMaxWidth())
                if (error != 0) Text(stringResource(error), color = MaterialTheme.colorScheme.error)
                result?.let { matches ->
                    if (matches.visits.isEmpty()) Text(stringResource(if (matches.nextCursor == null)
                        R.string.server_location_search_empty else R.string.server_location_search_partial))
                    else LazyColumn(Modifier.fillMaxWidth().heightIn(max = 200.dp),
                        verticalArrangement = Arrangement.spacedBy(5.dp)) {
                        items(matches.visits, key = { it.id }) { match ->
                            OutlinedCard(onClick = { onOpen(match) }, modifier = Modifier.fillMaxWidth()) {
                                Column(Modifier.padding(10.dp)) {
                                    Text(match.name ?: stringResource(R.string.server_location_search_unnamed),
                                        style = MaterialTheme.typography.titleSmall)
                                    Text(clock.format(Instant.ofEpochMilli(match.startMs)),
                                        style = MaterialTheme.typography.bodySmall)
                                }
                            }
                        }
                    }
                    val cursor = matches.nextCursor
                    val criteria = submitted
                    if (cursor != null && criteria != null) {
                        TextButton(onClick = { search(criteria, cursor) }, enabled = !busy) {
                            Text(stringResource(if (matches.visits.isEmpty()) R.string.server_location_search_continue
                                else R.string.server_location_search_more))
                        }
                    }
                }
            }
        },
        confirmButton = {
            Button(onClick = ::submit, enabled = (savedPlace != null || near != null || term.isNotBlank()) && !busy) {
                Text(stringResource(R.string.server_location_search_submit))
            }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) } },
    )
}

@Composable
private fun SavedPlacesDialog(phone: PhoneConnection, onDismiss: () -> Unit,
    onAccessLost: (ServerLocationState<Nothing>) -> Unit, onChoose: (SavedLocationPlace) -> Unit) {
    var state by remember { mutableStateOf<ServerLocationState<List<SavedLocationPlace>>>(ServerLocationState.Loading) }
    val format = remember { DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM) }
    LaunchedEffect(phone) {
        state = loadServerSavedPlaces(phone)
        when (state) {
            ServerLocationState.Unpaired -> onAccessLost(ServerLocationState.Unpaired)
            ServerLocationState.Forbidden -> onAccessLost(ServerLocationState.Forbidden)
            else -> Unit
        }
    }
    AlertDialog(onDismissRequest = onDismiss, title = { Text(stringResource(R.string.server_location_saved_places)) },
        text = {
            when (val current = state) {
                ServerLocationState.Loading -> LinearProgressIndicator(Modifier.fillMaxWidth())
                is ServerLocationState.Data -> if (current.report.isEmpty()) {
                    Text(stringResource(R.string.server_location_saved_places_empty))
                } else LazyColumn(Modifier.fillMaxWidth().heightIn(max = 280.dp),
                    verticalArrangement = Arrangement.spacedBy(5.dp)) {
                    items(current.report, key = { it.id }) { place ->
                        OutlinedCard(onClick = { onChoose(place) }, modifier = Modifier.fillMaxWidth()) {
                            Column(Modifier.padding(10.dp)) {
                                Text(place.name, style = MaterialTheme.typography.titleSmall)
                                Text(format.format(place.day), style = MaterialTheme.typography.bodySmall)
                                place.radiusMeters?.let { meters ->
                                    Text(stringResource(R.string.server_location_saved_place_radius_value, meters),
                                        style = MaterialTheme.typography.bodySmall)
                                }
                            }
                        }
                    }
                }
                else -> Text(stringResource(R.string.server_location_saved_places_failed))
            }
        }, confirmButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) } })
}

@Composable
internal fun LocationSearchDates(day: LocalDate, from: LocalDate?, to: LocalDate?, enabled: Boolean = true,
    change: (LocalDate?, LocalDate?) -> Unit) {
    val context = LocalContext.current
    val date = remember { DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM) }
    fun selectDate(current: LocalDate?, update: (LocalDate) -> Unit) {
        val initial = current ?: day
        DatePickerDialog(context, { _, year, month, dayOfMonth -> update(LocalDate.of(year, month + 1, dayOfMonth)) },
            initial.year, initial.monthValue - 1, initial.dayOfMonth).show()
    }
    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        OutlinedButton(onClick = { selectDate(from) { change(it, to) } }, enabled = enabled, modifier = Modifier.weight(1f)) {
            Text(from?.format(date) ?: stringResource(R.string.server_location_search_from))
        }
        OutlinedButton(onClick = { selectDate(to) { change(from, it) } }, enabled = enabled, modifier = Modifier.weight(1f)) {
            Text(to?.format(date) ?: stringResource(R.string.server_location_search_to))
        }
    }
    if (from != null || to != null) {
        TextButton(onClick = { change(null, null) }, enabled = enabled) { Text(stringResource(R.string.server_location_search_dates_clear)) }
    }
}

@Composable
private fun PlaceSearchPinDialog(searchMap: PlaceSearchMap, initial: HistoryCoordinate?, onDismiss: () -> Unit,
    onChoose: (HistoryCoordinate) -> Unit) {
    var map by remember { mutableStateOf<RouteMapView?>(null) }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.server_location_search_pick_on_map)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(stringResource(R.string.server_location_search_pick_instruction))
                VisitPinMap(searchMap.items, null, searchMap.region, initial) { map = it }
                if (searchMap.region == null) Text(stringResource(R.string.map_track_only), style = MaterialTheme.typography.bodySmall)
            }
        },
        confirmButton = {
            Button(enabled = map != null, onClick = {
                map?.model?.mapViewPosition?.center?.let { onChoose(HistoryCoordinate(it.latitude, it.longitude)) }
            }) { Text(stringResource(R.string.server_location_search_use_map_point)) }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) } },
    )
}
