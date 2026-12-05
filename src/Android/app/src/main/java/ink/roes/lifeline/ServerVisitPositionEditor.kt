package ink.roes.lifeline

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import java.io.File
import java.time.LocalDate
import kotlinx.coroutines.launch
import org.mapsforge.core.model.LatLong

@Composable
internal fun ServerVisitPositionEditor(phone: PhoneConnection, day: LocalDate, item: HistoryItem, items: List<HistoryItem>, region: File?,
    onDismiss: () -> Unit, onSaved: (String) -> Unit) {
    val scope = rememberCoroutineScope()
    val mapDescription = stringResource(R.string.server_location_map)
    var map by remember { mutableStateOf<RouteMapView?>(null) }
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableIntStateOf(0) }

    fun save(position: HistoryCoordinate?) {
        val visit = item.visitId ?: return
        if (busy) return
        busy = true
        error = 0
        scope.launch {
            val result = saveServerVisitPosition(phone, day, visit, position, item.visitName?.revision)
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
                Text(stringResource(R.string.server_location_position_guide))
                Box(Modifier.fillMaxWidth().height(220.dp), contentAlignment = Alignment.Center) {
                    AndroidView(
                        factory = { context -> RouteMapView(context, region).also {
                            it.setCenter(LatLong(0.0, 0.0))
                            it.contentDescription = mapDescription
                            map = it
                        } },
                        modifier = Modifier.fillMaxSize(),
                        onRelease = { it.destroyAll() },
                        update = {
                            it.displayHistory(items, item.id, item.id.takeIf { item.displayPaths.isNotEmpty() }, 0) {}
                        },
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
}
