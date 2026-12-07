package ink.roes.lifeline

import android.content.SharedPreferences
import android.os.SystemClock
import androidx.annotation.StringRes
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.repeatOnLifecycle
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import java.util.Locale
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

private enum class LocationSearchType { PLACE, TRIP, TRAVEL_SUMMARY, VISIT_MAP }

@Composable
internal fun ColumnScope.ServerLocationMap(
    day: LocalDate,
    lifecycle: Lifecycle,
    region: OfflineRegion,
    trackOnly: Boolean,
    place: PlaceSearchMatch?,
    openPlace: (PlaceSearchMatch) -> Unit,
    openDay: (LocalDate) -> Unit,
    showCredit: () -> Unit,
) {
    val context = LocalContext.current.applicationContext
    val phone = remember(context) { PhoneConnection(context) }
    val offlineDays = remember(context, phone) { OfflineLocationDays(context, phone) }
    val scope = rememberCoroutineScope()
    var savedDays by remember { mutableStateOf<List<OfflineLocationCopy>>(emptyList()) }
    var offlinePanel by remember { mutableStateOf(false) }
    var savingOffline by remember { mutableStateOf(false) }
    var offlineNotice by remember { mutableIntStateOf(0) }
    var refresh by remember { mutableIntStateOf(0) }
    var search by remember { mutableStateOf<LocationSearchType?>(null) }
    var searchMenu by remember { mutableStateOf(false) }
    var searchPin by remember(day, refresh) { mutableStateOf<HistoryCoordinate?>(null) }
    var calendar by remember { mutableStateOf(false) }
    var addingManual by remember(day, place, refresh) { mutableStateOf<ManualLocationKind?>(null) }
    var editedVisit by remember(place) { mutableStateOf<String?>(null) }
    var state by remember(day, place, refresh) { mutableStateOf<ServerLocationState<ServerLocationDay>>(ServerLocationState.Loading) }
    DisposableEffect(phone) {
        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, key -> if (key == "credential") refresh++ }
        phone.preferences.registerOnSharedPreferenceChangeListener(listener)
        onDispose { phone.preferences.unregisterOnSharedPreferenceChangeListener(listener) }
    }
    LaunchedEffect(offlineDays, lifecycle) {
        lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) { offlineDays.networkChanges().collect { refresh++ } }
    }
    LaunchedEffect(day, place, refresh, lifecycle) {
        lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) {
            try {
                savedDays = withContext(Dispatchers.IO) { offlineDays.days() }
                val loaded = loadServerLocationDay(phone, day, editedVisit ?: place?.id, offlineDays)
                state = loaded
                savedDays = withContext(Dispatchers.IO) { offlineDays.days() }
                val copy = (loaded as? ServerLocationState.Data)?.report?.offlineCopy
                if (copy != null) {
                    delay((copy.expiresElapsed - SystemClock.elapsedRealtime()).coerceAtLeast(0))
                    refresh++
                }
                awaitCancellation()
            } finally {
                state = ServerLocationState.Loading
            }
        }
    }

    val current = state
    val report = (current as? ServerLocationState.Data)?.report
    val online = report != null && report.offlineCopy == null
    fun accessLost(denied: ServerLocationState<Nothing>) {
        search = null
        calendar = false
        state = denied
        savedDays = emptyList()
        scope.launch { withContext(Dispatchers.IO) { offlineDays.acceptRevision(null) } }
    }
    Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp), horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically) {
        Text(current.zoneLabel(), modifier = Modifier.weight(1f), maxLines = 1, overflow = TextOverflow.Ellipsis,
            style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
        if (online) {
            if (report.hasTripSearch || report.hasTravelSummary || report.hasVisitMap) Box {
                TextButton(onClick = { searchMenu = true }) { Text(stringResource(R.string.server_location_search_submit)) }
                DropdownMenu(searchMenu, onDismissRequest = { searchMenu = false }) {
                    DropdownMenuItem(text = { Text(stringResource(R.string.server_location_search)) }, onClick = {
                        searchMenu = false
                        search = LocationSearchType.PLACE
                    })
                    if (report.hasTripSearch) DropdownMenuItem(text = { Text(stringResource(R.string.server_trip_search)) }, onClick = {
                        searchMenu = false
                        search = LocationSearchType.TRIP
                    })
                    if (report.hasTravelSummary) DropdownMenuItem(text = { Text(stringResource(R.string.server_travel_summary)) }, onClick = {
                        searchMenu = false
                        search = LocationSearchType.TRAVEL_SUMMARY
                    })
                    if (report.hasVisitMap) DropdownMenuItem(text = { Text(stringResource(R.string.server_visit_map)) }, onClick = {
                        searchMenu = false
                        search = LocationSearchType.VISIT_MAP
                    })
                }
            } else TextButton(onClick = { search = LocationSearchType.PLACE }) {
                Text(stringResource(R.string.server_location_search))
            }
        }
        if (online && report?.hasLocationCalendar == true)
            IconButton(onClick = { calendar = true }) {
                Icon(painterResource(R.drawable.ic_calendar), contentDescription = stringResource(R.string.server_location_calendar))
            }
        if (online)
            ManualLocationAddButton(ManualLocationKind.entries.filter(report::canManage)) { addingManual = it }
        if (report?.canSaveOffline == true || savedDays.isNotEmpty()) {
            IconButton(onClick = { offlineNotice = 0; offlinePanel = true }) {
                Icon(painterResource(R.drawable.ic_download), contentDescription = stringResource(R.string.server_location_offline_days))
            }
        }
        TextButton(onClick = { refresh++ }, enabled = current != ServerLocationState.Loading) {
            Text(stringResource(R.string.server_location_reload))
        }
    }
    if (offlinePanel) OfflineLocationDialog(savedDays, day, report?.canSaveOffline == true, savingOffline, offlineNotice,
        onOpen = { saved ->
            offlinePanel = false
            if (saved == day) refresh++ else openDay(saved)
        }, onRemove = { saved ->
            scope.launch {
                savedDays = withContext(Dispatchers.IO) { offlineDays.remove(saved); offlineDays.days() }
                if (report?.offlineCopy?.day == saved) refresh++
            }
        }, onSave = {
            savingOffline = true
            offlineNotice = 0
            scope.launch {
                val result = loadServerLocationDay(phone, day, offline = offlineDays, save = true)
                savedDays = withContext(Dispatchers.IO) { offlineDays.days() }
                savingOffline = false
                when (result) {
                    is ServerLocationState.Data -> state = result
                    ServerLocationState.Unpaired -> accessLost(ServerLocationState.Unpaired)
                    ServerLocationState.Forbidden -> accessLost(ServerLocationState.Forbidden)
                    else -> Unit
                }
                offlineNotice = if ((result as? ServerLocationState.Data)?.report?.offlineSaved == true)
                    R.string.server_location_offline_saved else R.string.server_location_offline_save_failed
            }
        }, onClose = { offlinePanel = false })
    if (current is ServerLocationState.Data) {
        current.report.offlineCopy?.let { copy ->
            val formatter = DateTimeFormatter.ofLocalizedDateTime(FormatStyle.SHORT).withZone(current.report.zone)
            Text(stringResource(R.string.server_location_offline_view, formatter.format(copy.savedAt)),
                Modifier.padding(horizontal = 16.dp, vertical = 4.dp), style = MaterialTheme.typography.bodySmall)
        }
        ServerLocationContent(current.report, region, trackOnly, editedVisit ?: place?.id, phone, day,
            addingManual.takeIf { online }, onCloseAdd = { addingManual = null },
            onSelectPin = { searchPin = it },
            onSaved = { editedVisit = it; refresh++ },
            onCorrection = { id, nextDay ->
                if (nextDay == day) { editedVisit = id; refresh++ }
                else openPlace(PlaceSearchMatch(id, "", nextDay, 0))
            }, onErased = {
                editedVisit = null
                openDay(day)
                refresh++
            }, showCredit = showCredit)
        fun openResult(match: PlaceSearchMatch) {
            search = null
            editedVisit = null
            if (place == match) refresh++ else openPlace(match)
        }
        if (online && search == LocationSearchType.PLACE) {
            val searchMap = remember(current.report, region, trackOnly) {
                current.report.takeIf { it.hasNearbyVisitSearch }?.let { report ->
                    PlaceSearchMap(report.intervals + report.positions, region.file.takeIf { region.installed && !trackOnly },
                        report.hasNearbyVisitSearchRadius)
                }
            }
            ServerPlaceSearch(phone, day, searchPin, searchMap, current.report.hasSavedPlaces, current.report.hasSavedPlaceSummary,
                onOpen = ::openResult,
                onDismiss = { search = null }, onAccessLost = ::accessLost)
        }
        if (online && search == LocationSearchType.TRIP) ServerTripSearch(phone, day, onOpen = ::openResult,
            onDismiss = { search = null }, onAccessLost = ::accessLost)
        if (online && search == LocationSearchType.TRAVEL_SUMMARY) ServerTravelSummary(phone, day, onOpen = { next ->
            search = null
            editedVisit = null
            if (next == day) refresh++
            openDay(next)
        }, onDismiss = { search = null }, onAccessLost = ::accessLost)
        if (online && search == LocationSearchType.VISIT_MAP) ServerVisitMap(phone, day, region, trackOnly, showCredit,
            onOpen = ::openResult, onDismiss = { search = null }, onAccessLost = ::accessLost)
        if (online && calendar) ServerLocationCalendar(phone, day, lifecycle, current.report.previousRecordedDay,
            current.report.nextRecordedDay, onDay = { next ->
            calendar = false
            editedVisit = null
            if (next == day) refresh++
            openDay(next)
        }, onDismiss = { calendar = false }, onAccessLost = ::accessLost)
    } else {
        val message = when (current) {
            ServerLocationState.Loading -> R.string.server_location_loading
            ServerLocationState.Unpaired -> R.string.server_location_unpaired
            ServerLocationState.Forbidden -> R.string.server_location_forbidden
            ServerLocationState.Unsupported -> R.string.server_location_unsupported
            ServerLocationState.Unavailable -> R.string.server_location_unavailable
            ServerLocationState.Conflict -> R.string.server_location_name_stale
            else -> error("A report renders in the location view.")
        }
        Column(Modifier.fillMaxWidth().padding(16.dp), verticalArrangement = Arrangement.spacedBy(14.dp)) {
            if (current == ServerLocationState.Loading) LinearProgressIndicator(Modifier.fillMaxWidth())
            Text(stringResource(message), style = MaterialTheme.typography.bodyMedium)
        }
    }
}

@Composable
private fun OfflineLocationDialog(savedDays: List<OfflineLocationCopy>, day: LocalDate, canSave: Boolean,
    busy: Boolean, notice: Int, onOpen: (LocalDate) -> Unit, onRemove: (LocalDate) -> Unit, onSave: () -> Unit, onClose: () -> Unit) {
    val date = remember { DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM) }
    AlertDialog(
        onDismissRequest = onClose,
        title = { Text(stringResource(R.string.server_location_offline_days)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(stringResource(R.string.server_location_offline_help, OfflineLocationDays.MaximumDays))
                if (savedDays.isEmpty()) Text(stringResource(R.string.server_location_offline_empty))
                else LazyColumn(Modifier.heightIn(max = 220.dp)) {
                    items(savedDays, key = { it.day.toEpochDay() }) { copy ->
                        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                            val label = date.format(copy.day)
                            TextButton(onClick = { onOpen(copy.day) }, enabled = !busy, modifier = Modifier.weight(1f)) { Text(label) }
                            IconButton(onClick = { onRemove(copy.day) }, enabled = !busy) {
                                Icon(painterResource(R.drawable.ic_delete), contentDescription =
                                    stringResource(R.string.server_location_offline_remove, label))
                            }
                        }
                    }
                }
                if (busy) LinearProgressIndicator(Modifier.fillMaxWidth())
                if (notice != 0) Text(stringResource(notice), style = MaterialTheme.typography.bodySmall)
            }
        },
        confirmButton = {
            if (canSave) TextButton(onClick = onSave, enabled = !busy) {
                Text(stringResource(if (savedDays.any { it.day == day }) R.string.server_location_offline_replace
                    else R.string.server_location_offline_save))
            }
        },
        dismissButton = { TextButton(onClick = onClose) { Text(stringResource(R.string.map_done)) } },
    )
}

@Composable
private fun ServerLocationState<ServerLocationDay>.zoneLabel(): String =
    if (this is ServerLocationState.Data) report.zone.id else stringResource(R.string.server_location_title)

@Composable
private fun ManualLocationAddButton(kinds: List<ManualLocationKind>, select: (ManualLocationKind) -> Unit) {
    if (kinds.isEmpty()) return
    var choose by remember(kinds) { mutableStateOf(false) }
    val only = kinds.singleOrNull()
    Box {
        IconButton(onClick = { if (only == null) choose = true else select(only) }) {
            Icon(painterResource(R.drawable.ic_add), contentDescription =
                stringResource(only?.addLabel() ?: R.string.server_location_manual_choose_kind))
        }
        if (only == null) DropdownMenu(choose, onDismissRequest = { choose = false }) {
            kinds.forEach { kind ->
                DropdownMenuItem(text = { Text(stringResource(kind.addLabel())) }, onClick = {
                    choose = false
                    select(kind)
                })
            }
        }
    }
}

@StringRes
private fun ManualLocationKind.addLabel() =
    if (this == ManualLocationKind.TRIP) R.string.server_location_manual_trip_add else R.string.server_location_manual_add

@Composable
@OptIn(ExperimentalLayoutApi::class)
private fun ColumnScope.ServerLocationContent(report: ServerLocationDay, region: OfflineRegion, trackOnly: Boolean,
    visit: String?, phone: PhoneConnection, day: LocalDate, addingManual: ManualLocationKind?, onCloseAdd: () -> Unit, onSaved: (String) -> Unit,
    onSelectPin: (HistoryCoordinate?) -> Unit,
    onCorrection: (String, LocalDate) -> Unit, onErased: () -> Unit, showCredit: () -> Unit) {
    val initial = visit?.let { id -> report.intervals.firstOrNull {
        it.id == id || it.visitId == id || it.visitName?.id == id || it.tripId == id || it.tripMode?.id == id
    } }
    var selected by remember(report, visit) { mutableStateOf(initial?.id) }
    var target by remember(report, visit) { mutableStateOf(initial?.id?.takeIf { initial.displayPaths.isNotEmpty() }) }
    var fit by remember(report) { mutableIntStateOf(0) }
    val plotted = remember(report) { (report.intervals + report.positions).filter { it.displayPaths.isNotEmpty() } }
    val list = rememberLazyListState()
    var listFocusRequest by remember(report) { mutableIntStateOf(0) }
    val groups = remember(report) { report.timelineGroups() }
    val selectedItem = (report.intervals + report.positions).firstOrNull { it.id == selected }
    val otherSource = groups.firstOrNull { it.size == 2 && it.any { item -> item.id == selected } }
        ?.firstOrNull { it.id != selected }
    val pin = selectedItem?.displayPaths?.singleOrNull()?.singleOrNull().takeIf { report.hasNearbyVisitSearch }
    LaunchedEffect(pin) { onSelectPin(pin) }
    var editing by remember(report, selected) { mutableStateOf(false) }
    var correcting by remember(report, selected) { mutableStateOf(false) }
    var positioning by remember(report, selected) { mutableStateOf(false) }
    var positionSuggestion by remember(report, selected) { mutableStateOf<OsmPlaceSuggestion?>(null) }
    var estimateOpen by remember(report, selected) { mutableStateOf(false) }
    var reviewHours by remember(report) { mutableStateOf(false) }
    var eraseGoogle by remember(report, selected) { mutableStateOf(false) }
    var manualItem by remember(report) { mutableStateOf<HistoryItem?>(null) }
    val withRegion = region.installed && !trackOnly
    val mapDescription = stringResource(R.string.server_location_map)
    var unreadable by remember(withRegion, region.generation) { mutableStateOf(false) }

    val manualKind = manualItem?.manualVersion?.kind ?: addingManual
    if (manualKind != null && report.canManage(manualKind)) {
        fun close() {
            manualItem = null
            onCloseAdd()
        }
        ServerManualLocationEditor(phone, day, report.zone, manualKind, manualItem, plotted, region.file.takeIf { withRegion },
            onDismiss = ::close,
            onSaved = { id, nextDay -> close(); onCorrection(id, nextDay) },
            onErased = { close(); onErased() })
    }

    if (reviewHours) ServerLocationHours(report, onDismiss = { reviewHours = false })
    if (plotted.isEmpty() && report.hours.isNotEmpty()) {
        TextButton(onClick = { reviewHours = true }, modifier = Modifier.padding(horizontal = 12.dp)) {
            Text(stringResource(R.string.server_location_hours))
        }
    }

    if (visit != null && initial == null) {
        Text(stringResource(R.string.server_location_search_missing), Modifier.padding(horizontal = 16.dp, vertical = 6.dp))
    } else if (plotted.isEmpty() && report.intervals.isEmpty()) {
        Text(stringResource(R.string.server_location_empty), Modifier.padding(16.dp))
        return
    }

    if (plotted.isNotEmpty()) {
        Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp), horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically) {
            val label = when {
                unreadable -> R.string.map_invalid
                withRegion -> R.string.map_credit
                else -> R.string.map_track_only
            }
            if (withRegion && !unreadable) {
                TextButton(onClick = showCredit, modifier = Modifier.weight(1f, fill = false)) {
                    Text(stringResource(label), style = MaterialTheme.typography.labelSmall)
                }
            } else {
                Text(stringResource(label), modifier = Modifier.weight(1f, fill = false), style = MaterialTheme.typography.labelSmall)
            }
            TextButton(onClick = { target = null; fit++ }) { Text(stringResource(R.string.server_location_fit)) }
            if (report.hours.isNotEmpty()) {
                IconButton(onClick = { reviewHours = true }) {
                    Icon(painterResource(R.drawable.ic_clock), contentDescription = stringResource(R.string.server_location_hours))
                }
            }
        }
        key(withRegion, region.generation) {
            AndroidView(
                factory = { context -> RouteMapView(context, region.file.takeIf { withRegion }).also {
                    unreadable = it.unreadableRegion
                    it.contentDescription = mapDescription
                } },
                modifier = Modifier.weight(1.25f).fillMaxWidth().clipToBounds(),
                onRelease = { it.destroyAll() },
                update = { it.displayHistory(plotted, selected, target, fit) { id ->
                    selected = id
                    listFocusRequest++
                } },
            )
        }
    }
    if (selectedItem != null) {
        val caption = listOfNotNull(selectedItem.title(), selectedItem.times(report.zone), locationDurationText(selectedItem))
        Text(caption.joinToString(" · "), Modifier.padding(horizontal = 16.dp, vertical = 6.dp),
            style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.primary)
        key(selectedItem.id) {
            val mapFile = region.file.takeIf { withRegion && !unreadable }
            val unnamed = selectedItem.name == null && selectedItem.reusedName == null &&
                otherSource?.name == null && otherSource?.reusedName == null
            val recorded = selectedItem.paths.singleOrNull()?.singleOrNull() ?: selectedItem.visitName?.position
            if (!positioning && selectedItem.visitId != null && unnamed && mapFile != null && recorded != null) {
                key(region.generation, recorded) {
                    NearbyOsmPlace(mapFile, recorded, canReview = report.canEditVisitPosition) { place ->
                        positionSuggestion = place
                        positioning = true
                    }
                }
            }
            FlowRow(Modifier.padding(horizontal = 8.dp)) {
                if (otherSource != null) TextButton(onClick = {
                    selected = otherSource.id
                    target = otherSource.id
                    fit++
                    listFocusRequest++
                }) { Text(stringResource(R.string.server_location_other_source)) }
                if (report.canEditVisitNames && selectedItem.visitId != null) {
                    TextButton(onClick = { editing = true }) { Text(stringResource(R.string.server_location_name_visit)) }
                }
                if (report.canEditLocationCorrections && (selectedItem.visitId != null || selectedItem.tripId != null)) {
                    val action = stringResource(
                        if (selectedItem.visitId != null) R.string.server_location_edit_times else R.string.server_location_edit_mode,
                    )
                    TextButton(onClick = { correcting = true }) { Text(action) }
                }
                if (report.canEditVisitPosition && selectedItem.visitId != null) {
                    TextButton(onClick = { positionSuggestion = null; positioning = true }) {
                        Text(stringResource(R.string.server_location_edit_position))
                    }
                }
                val editableKind = selectedItem.manualVersion?.kind?.takeIf(report::canManage)
                if (editableKind != null) {
                    TextButton(onClick = { manualItem = selectedItem }) {
                        Text(stringResource(if (editableKind == ManualLocationKind.TRIP) R.string.server_location_manual_trip_edit
                            else R.string.server_location_manual_edit))
                    }
                }
                if (selectedItem.travelEstimate != null) TextButton(onClick = { estimateOpen = true }) {
                    Text(stringResource(R.string.server_location_travel_estimate))
                }
                if (report.canEraseGoogleRecords && selectedItem.googleRecordId != null) {
                    TextButton(onClick = { eraseGoogle = true }) { Text(stringResource(R.string.server_location_erase_google_record)) }
                }
            }
            if (editing) ServerVisitNameEditor(phone, day, selectedItem, report.canReuseVisitNames,
                report.hasSavedPlaceRadius, onDismiss = { editing = false },
                onSaved = { id -> editing = false; onSaved(id) })
            if (correcting) ServerLocationCorrectionEditor(phone, day, report.zone, selectedItem, onDismiss = { correcting = false },
                onSaved = { id, nextDay -> correcting = false; onCorrection(id, nextDay) })
            if (positioning) ServerVisitPositionEditor(phone, day, selectedItem, plotted, region.file.takeIf { withRegion },
                canSaveName = report.canSaveVisitNameWithPosition,
                initialSuggestion = positionSuggestion,
                onDismiss = { positioning = false }, onSaved = { id -> positioning = false; onSaved(id) })
            if (estimateOpen) selectedItem.travelEstimate?.let { estimate ->
                ServerTravelEstimateDialog(estimate, report.zone, onDismiss = { estimateOpen = false })
            }
            if (eraseGoogle) selectedItem.googleRecordId?.let { id ->
                ServerGoogleRecordErase(phone, id, selectedItem.visitName?.revision ?: selectedItem.tripMode?.revision ?: id,
                    selectedItem.title(), onDismiss = { eraseGoogle = false }, onErased = onErased,
                    onRefresh = { onSaved(id) })
            }
        }
    }
    if (report.truncated) Text(stringResource(R.string.server_location_truncated), Modifier.padding(horizontal = 16.dp),
        style = MaterialTheme.typography.bodySmall)
    if (report.positions.isNotEmpty()) Text(stringResource(R.string.server_location_positions, report.positions.size),
        Modifier.padding(horizontal = 16.dp, vertical = 3.dp), style = MaterialTheme.typography.bodySmall)

    if (report.intervals.isNotEmpty()) {
        val listDescription = stringResource(R.string.server_location_event_list)
        LaunchedEffect(initial, listFocusRequest) {
            val requested = if (listFocusRequest == 0) initial?.id else selected
            val index = groups.indexOfFirst { group -> group.any { it.id == requested } }
            if (index >= 0) list.scrollToItem(index)
        }
        LazyColumn(Modifier.fillMaxWidth().weight(1f).semantics { contentDescription = listDescription },
            state = list, contentPadding = PaddingValues(12.dp),
            verticalArrangement = Arrangement.spacedBy(7.dp)) {
            items(groups, key = { it.first().id }) { group ->
                Column(verticalArrangement = Arrangement.spacedBy(3.dp)) {
                    if (group.size > 1) Text(stringResource(if (group.first().kind.isVisit) R.string.server_location_matching_visits
                        else R.string.server_location_matching_trips), Modifier.padding(horizontal = 12.dp),
                        style = MaterialTheme.typography.labelMedium)
                    for (item in group) {
                        val colors = CardDefaults.cardColors(containerColor = if (selected == item.id)
                            MaterialTheme.colorScheme.primaryContainer else MaterialTheme.colorScheme.surfaceVariant)
                        if (item.displayPaths.isNotEmpty() || (report.canEditVisitNames && item.visitId != null) ||
                            (report.canEditLocationCorrections && (item.visitId != null || item.tripId != null))) {
                            Card(onClick = {
                                selected = item.id
                                target = item.id
                                fit++
                            }, colors = colors, modifier = Modifier.fillMaxWidth()) { TimelineItem(item, report.zone) }
                        } else Card(colors = colors, modifier = Modifier.fillMaxWidth()) { TimelineItem(item, report.zone) }
                    }
                }
            }
        }
    }
}

@Composable
private fun TimelineItem(item: HistoryItem, zone: ZoneId) {
    Column(Modifier.padding(12.dp), verticalArrangement = Arrangement.spacedBy(3.dp)) {
        Text(item.title(), style = MaterialTheme.typography.titleSmall)
        Text(item.times(zone), style = MaterialTheme.typography.bodySmall)
        val source = when (item.kind) {
            HistoryKind.PHONE -> if (item.importedGpx) R.string.server_location_gpx else R.string.server_location_phone
            HistoryKind.SIMULATION, HistoryKind.PHONE_GAP -> R.string.server_location_phone
            HistoryKind.PHONE_STOP, HistoryKind.PHONE_TRIP -> R.string.server_location_phone_estimate
            HistoryKind.MANUAL_VISIT -> R.string.server_location_manual_visit
            HistoryKind.MANUAL_TRIP -> R.string.server_location_manual_trip
            else -> R.string.server_location_google
        }
        Text(stringResource(source),
            style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        if (item.reusedName != null)
            Text(stringResource(R.string.server_location_known_place), style = MaterialTheme.typography.labelSmall)
        if (item.visitName?.arrivalMs != null || item.visitName?.position != null || item.tripMode?.mode != null)
            Text(stringResource(R.string.server_location_corrected), style = MaterialTheme.typography.labelSmall)
        if (item.visitName?.position != null) {
            item.paths.singleOrNull()?.singleOrNull()?.let { source ->
                Text(stringResource(R.string.server_location_original_position, source.latitude, source.longitude),
                    style = MaterialTheme.typography.labelSmall)
            }
        }
        if (item.visitName?.arrivalMs != null)
            Text(stringResource(R.string.server_location_original_times, historyTimes(item.startMs, item.endMs, zone)),
                style = MaterialTheme.typography.labelSmall)
        for (detail in locationTimeDetails(item, zone))
            Text(detail, style = MaterialTheme.typography.labelSmall)
        item.arrivalAfterMs?.takeIf { item.visitName?.arrivalMs == null }?.let {
            Text(stringResource(R.string.server_location_arrival, historyTimes(it, item.startMs, zone)),
                style = MaterialTheme.typography.labelSmall)
        }
        item.departureBeforeMs?.takeIf { item.visitName?.departureMs == null }?.let {
            Text(stringResource(R.string.server_location_departure, historyTimes(item.endMs, it, zone)),
                style = MaterialTheme.typography.labelSmall)
        }
        item.distanceMeters?.let { Text(stringResource(R.string.server_location_distance, it / 1000), style = MaterialTheme.typography.labelSmall) }
        if (item.untimed) Text(stringResource(R.string.server_location_untimed), style = MaterialTheme.typography.labelSmall)
    }
}

@StringRes
private fun HistoryItem.titleKey(): Int = when (kind) {
    HistoryKind.VISIT, HistoryKind.PHONE_STOP, HistoryKind.MANUAL_VISIT -> R.string.server_location_visit
    HistoryKind.MANUAL_TRIP -> R.string.server_location_manual_trip
    HistoryKind.GOOGLE_PATH -> R.string.server_location_google_path
    HistoryKind.POSITION -> R.string.server_location_fix
    HistoryKind.PHONE -> if (importedGpx) R.string.server_location_gpx_track else R.string.server_location_phone_route
    HistoryKind.SIMULATION -> R.string.server_location_simulation
    HistoryKind.PHONE_TRIP -> R.string.server_location_trip
    HistoryKind.PHONE_GAP -> R.string.server_location_gap
    HistoryKind.TRIP -> googleTravelTitle(category)
}

@StringRes
internal fun googleTravelTitle(category: String?) = when (category) {
        "WALKING", "ON_FOOT" -> R.string.travel_walk
        "CYCLING" -> R.string.travel_cycle
        "IN_VEHICLE", "IN_PASSENGER_VEHICLE" -> R.string.travel_vehicle
        "IN_TRAIN" -> R.string.travel_train
        "IN_BUS" -> R.string.server_location_bus
        "IN_SUBWAY" -> R.string.server_location_subway
        "IN_TRAM" -> R.string.server_location_tram
        "RUNNING" -> R.string.server_location_running
        "FLYING" -> R.string.server_location_flight
        else -> R.string.server_location_trip
}

@Composable
private fun HistoryItem.title() = reusedName ?: name ?: stringResource(
    locationModeOptions[tripMode?.mode] ?: estimatedModeLabels[travelEstimate?.mode]
        ?: if (travelEstimate?.mixed == true) R.string.server_location_travel_mixed else titleKey(),
)

private val estimatedModeLabels = mapOf(
    "WALKING" to R.string.travel_walk,
    "CYCLING" to R.string.travel_cycle,
    "VEHICLE" to R.string.server_location_travel_vehicle,
)

@Composable
private fun ServerTravelEstimateDialog(estimate: TravelEstimateInfo, zone: ZoneId, onDismiss: () -> Unit) {
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.server_location_travel_estimate)) },
        text = {
            LazyColumn(Modifier.fillMaxWidth().heightIn(max = 300.dp),
                verticalArrangement = Arrangement.spacedBy(8.dp)) {
                items(estimate.legs, key = { it.startMs }) { leg ->
                    val mode = stringResource(estimatedModeLabels[leg.mode] ?: R.string.travel_unknown)
                    Text("${historyTimes(leg.startMs, leg.endMs, zone)} · $mode")
                }
                if (estimate.truncated) item {
                    Text(stringResource(R.string.server_location_travel_estimate_truncated))
                }
            }
        },
        confirmButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.map_done)) } },
    )
}

private fun HistoryItem.times(zone: ZoneId) = historyTimes(displayStart, displayEnd, zone)

internal fun historyTimes(startMs: Long, endMs: Long, zone: ZoneId, includeYear: Boolean = false): String {
    val locale = Locale.getDefault()
    val day = DateTimeFormatter.ofPattern(if (includeYear) "d MMM uuuu" else "d MMM", locale).withZone(zone)
    val clock = DateTimeFormatter.ofPattern("HH:mm O", locale).withZone(zone)
    val start = Instant.ofEpochMilli(startMs)
    val end = Instant.ofEpochMilli(endMs)
    val first = day.format(start)
    if (start == end) return "$first, ${clock.format(start)}"
    val last = day.format(end)
    val precision = if (first == last && clock.format(start) == clock.format(end))
        DateTimeFormatter.ofPattern("HH:mm:ss O", locale).withZone(zone) else clock
    val suffix = if (first == last) "" else "$last, "
    return "$first, ${precision.format(start)} – $suffix${precision.format(end)}"
}
