package ink.roes.lifeline

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import java.io.File
import java.time.LocalDate
import kotlin.math.roundToInt
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.launch
import org.mapsforge.core.model.LatLong

@Composable
internal fun ServerVisitPositionEditor(phone: PhoneConnection, day: LocalDate, item: HistoryItem, items: List<HistoryItem>, region: File?,
    canSaveName: Boolean, onDismiss: () -> Unit, onSaved: (String) -> Unit) {
    val scope = rememberCoroutineScope()
    var map by remember { mutableStateOf<RouteMapView?>(null) }
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableIntStateOf(0) }
    val recorded = item.paths.singleOrNull()?.singleOrNull() ?: item.visitName?.position
    val offerName = canSaveName && item.visitName?.reuseName != true
    var suggestions by remember { mutableStateOf<List<OsmPlaceSuggestion>?>(null) }
    var preview by remember { mutableStateOf<OsmPlaceSuggestion?>(null) }
    var useName by remember { mutableStateOf(false) }
    var searching by remember { mutableStateOf(false) }
    var searchFailed by remember { mutableStateOf(false) }
    var showingSuggestions by remember { mutableStateOf(false) }

    fun search() {
        if (region == null || recorded == null || searching || busy) return
        showingSuggestions = true
        searching = true
        suggestions = null
        searchFailed = false
        scope.launch {
            try {
                suggestions = findOfflineOsmPlaces(region, recorded)
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                searchFailed = true
            } finally {
                searching = false
            }
        }
    }

    fun review(place: OsmPlaceSuggestion) {
        val view = map ?: return
        preview = place
        showingSuggestions = false
        view.setCenter(LatLong(place.position.latitude, place.position.longitude))
        view.setZoomLevel(16)
    }

    fun save(position: HistoryCoordinate?) {
        val visit = item.visitId ?: return
        if (busy) return
        busy = true
        error = 0
        val name = preview?.name.takeIf { position != null && useName && offerName }
        scope.launch {
            val result = saveServerVisitPosition(phone, day, visit, position, item.visitName?.revision, name)
            error = when (result) {
                is ServerLocationState.Data -> {
                    onSaved(if (item.kind == HistoryKind.VISIT) visit else result.report.id)
                    0
                }
                ServerLocationState.Conflict, ServerLocationState.Unsupported -> R.string.server_location_correction_stale
                ServerLocationState.Forbidden -> R.string.server_location_correction_forbidden
                else -> R.string.server_location_correction_failed
            }
            busy = false
        }
    }

    AlertDialog(
        onDismissRequest = { if (!busy) onDismiss() },
        title = { Text(stringResource(R.string.server_location_edit_position)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                val place = preview
                if (place == null) {
                    Text(stringResource(R.string.server_location_position_guide))
                } else {
                    Text(stringResource(R.string.server_location_osm_preview, place.name),
                        style = MaterialTheme.typography.bodySmall)
                    if (offerName) Row(
                        Modifier.fillMaxWidth().toggleable(useName, enabled = !busy, role = Role.Checkbox,
                            onValueChange = { useName = it }),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        Checkbox(checked = useName, onCheckedChange = null, enabled = !busy)
                        Text(stringResource(R.string.server_location_osm_use_name))
                    }
                }
                VisitPinMap(items, item.id.takeIf { item.displayPaths.isNotEmpty() }, region) { map = it }
                if (region != null && recorded != null) {
                    OutlinedButton(onClick = ::search, enabled = !busy && !searching, modifier = Modifier.fillMaxWidth()) {
                        Text(stringResource(R.string.server_location_osm_search))
                    }
                }
                if (item.visitName?.position != null)
                    TextButton(onClick = { save(null) }, enabled = !busy) {
                        Text(stringResource(R.string.server_location_restore_position))
                    }
                if (error != 0) Text(stringResource(error), color = MaterialTheme.colorScheme.error)
            }
        },
        confirmButton = {
            Button(enabled = map != null && !busy, onClick = {
                map?.model?.mapViewPosition?.center?.let { save(HistoryCoordinate(it.latitude, it.longitude)) }
            }) {
                Text(stringResource(R.string.server_location_save_position))
            }
        },
        dismissButton = { TextButton(onClick = onDismiss, enabled = !busy) { Text(stringResource(R.string.cancel)) } },
    )
    if (showingSuggestions) AlertDialog(
        onDismissRequest = { showingSuggestions = false },
        title = { Text(stringResource(R.string.server_location_osm_search)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                when {
                    searching -> LinearProgressIndicator(Modifier.fillMaxWidth())
                    searchFailed -> Text(stringResource(R.string.server_location_osm_failed))
                    suggestions?.isEmpty() == true -> Text(stringResource(R.string.server_location_osm_empty))
                }
                for (place in suggestions.orEmpty()) {
                    OutlinedCard(onClick = { review(place) }, enabled = map != null, modifier = Modifier.fillMaxWidth()) {
                        Column(Modifier.padding(10.dp)) {
                            Text(place.name, style = MaterialTheme.typography.titleSmall)
                            Text(stringResource(R.string.server_location_osm_distance, place.distanceMeters.roundToInt()),
                                style = MaterialTheme.typography.bodySmall)
                        }
                    }
                }
                if (!suggestions.isNullOrEmpty()) Text(stringResource(R.string.map_credit),
                    style = MaterialTheme.typography.labelSmall)
            }
        },
        confirmButton = { TextButton(onClick = { showingSuggestions = false }) { Text(stringResource(R.string.cancel)) } },
    )
}

@Composable
internal fun VisitPinMap(items: List<HistoryItem>, focus: String?, region: File?, initialPosition: HistoryCoordinate? = null,
    onReady: (RouteMapView) -> Unit) {
    val mapDescription = stringResource(R.string.server_location_map)
    Box(Modifier.fillMaxWidth().height(220.dp), contentAlignment = Alignment.Center) {
        AndroidView(
            factory = { context -> RouteMapView(context, region).also {
                it.setCenter(LatLong(0.0, 0.0))
                it.contentDescription = mapDescription
                onReady(it)
            } },
            modifier = Modifier.fillMaxSize(),
            onRelease = { it.destroyAll() },
            update = { it.displayHistory(items, focus, focus, 0, initialPosition) {} },
        )
        Canvas(Modifier.size(24.dp)) {
            val horizontal = Offset(size.width / 2, 0f)
            val vertical = Offset(0f, size.height / 2)
            drawLine(Color.White, center - horizontal, center + horizontal, 4.dp.toPx())
            drawLine(Color.White, center - vertical, center + vertical, 4.dp.toPx())
            drawLine(Color.Black, center - horizontal, center + horizontal, 2.dp.toPx())
            drawLine(Color.Black, center - vertical, center + vertical, 2.dp.toPx())
        }
    }
}
