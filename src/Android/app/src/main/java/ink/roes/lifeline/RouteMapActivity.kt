package ink.roes.lifeline

import android.app.DatePickerDialog
import android.content.ActivityNotFoundException
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.activity.viewModels
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Modifier
import androidx.compose.ui.Alignment
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import java.time.LocalDate
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import java.util.UUID
import org.mapsforge.map.android.graphics.AndroidGraphicFactory

class RouteMapActivity : ComponentActivity() {
    private companion object { var graphicsInitialized = false }
    private val region by viewModels<OfflineRegion>()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        if (!graphicsInitialized) {
            AndroidGraphicFactory.createInstance(application)
            graphicsInitialized = true
        }
        val history = JournalDatabase.open(this).routes()
        setContent { MaterialTheme { Surface { MapScreen(history) } } }
    }

    @Composable
    private fun MapScreen(history: RouteHistory) {
        val zone = ZoneId.systemDefault()
        var epochDay by rememberSaveable { mutableLongStateOf(LocalDate.now(zone).toEpochDay()) }
        val day = LocalDate.ofEpochDay(epochDay)
        var settings by rememberSaveable { mutableStateOf(false) }
        var trackOnly by rememberSaveable { mutableStateOf(false) }
        var linkFailed by remember { mutableStateOf(false) }
        val places by remember { history.places() }.collectAsState(initial = emptyList())
        var visits by rememberSaveable { mutableStateOf(false) }
        var picking by rememberSaveable { mutableStateOf(false) }
        var editId by rememberSaveable { mutableStateOf<String?>(null) }
        var newLatitude by rememberSaveable { mutableStateOf<Double?>(null) }
        var newLongitude by rememberSaveable { mutableDoubleStateOf(0.0) }
        fun closeEditor() { editId = null; newLatitude = null }
        fun openLink(url: String) {
            try { startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url))) }
            catch (_: ActivityNotFoundException) { linkFailed = true }
        }
        val picker = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
            if (uri != null) { region.importFile(uri); trackOnly = false }
        }
        Column(Modifier.fillMaxSize().safeDrawingPadding()) {
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                TextButton(onClick = { finish() }) { Text(stringResource(R.string.map_back)) }
                TextButton(onClick = { settings = true }) { Text(stringResource(R.string.map_region)) }
            }
            key(epochDay, zone) {
                val start = day.atStartOfDay(zone).toInstant().toEpochMilli()
                val end = day.plusDays(1).atStartOfDay(zone).toInstant().toEpochMilli()
                Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                    TextButton(onClick = {
                        DatePickerDialog(this@RouteMapActivity, { _, year, month, date ->
                            epochDay = LocalDate.of(year, month + 1, date).toEpochDay()
                        }, day.year, day.monthValue - 1, day.dayOfMonth).show()
                    }) { Text(day.format(DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM))) }
                    TextButton(onClick = { visits = !visits; picking = false }) {
                        Text(stringResource(if (visits) R.string.place_show_map else R.string.route_insights))
                    }
                }
                if (visits) {
                    PlacePanel(history, places, start, end, zone, add = { visits = false; picking = true },
                        edit = { editId = it.id })
                } else DayMap(history, places, start, end, zone, picking, trackOnly, cancel = {
                    picking = false
                    visits = true
                }, choose = { latitude, longitude ->
                    newLatitude = latitude
                    newLongitude = longitude
                    editId = UUID.randomUUID().toString()
                    picking = false
                    visits = true
                }, showCredit = { openLink("https://www.openstreetmap.org/copyright") })
            }
        }
        editId?.let { id ->
            val place = newLatitude?.let { NamedPlace(id, "", it, newLongitude, 100) } ?: places.find { it.id == id }
            if (place != null) key(id) { PlaceEditor(history, place, ::closeEditor) }
        }
        if (settings) AlertDialog(onDismissRequest = { settings = false },
            title = { Text(stringResource(R.string.map_region)) }, text = {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    Text(stringResource(R.string.map_import_help))
                    TextButton(onClick = { openLink("https://download.mapsforge.org/maps/v5/") }) {
                        Text(stringResource(R.string.map_download))
                    }
                    OutlinedButton(enabled = !region.busy, onClick = { picker.launch(arrayOf("*/*")) }) {
                        Text(stringResource(R.string.map_import))
                    }
                    if (region.busy) Text(stringResource(R.string.map_copying))
                    if (region.failed) Text(stringResource(R.string.map_invalid))
                    if (region.installed) {
                        TextButton(onClick = { trackOnly = !trackOnly }) {
                            Text(stringResource(if (trackOnly) R.string.map_show_region else R.string.map_hide_region))
                        }
                        TextButton(enabled = !region.busy, onClick = region::remove) { Text(stringResource(R.string.map_remove)) }
                    }
                    TextButton(onClick = { openLink("https://github.com/mapsforge/mapsforge/tree/0.25.0#license") }) {
                        Text(stringResource(R.string.map_license))
                    }
                }
            }, confirmButton = { TextButton(onClick = { settings = false }) { Text(stringResource(R.string.map_done)) } })
        if (linkFailed) AlertDialog(onDismissRequest = { linkFailed = false },
            text = { Text(stringResource(R.string.map_browser_missing)) },
            confirmButton = { TextButton(onClick = { linkFailed = false }) { Text(stringResource(R.string.map_done)) } })
    }

    @Composable
    private fun ColumnScope.DayMap(history: RouteHistory, places: List<NamedPlace>, start: Long, end: Long,
        zone: ZoneId, picking: Boolean, trackOnly: Boolean, cancel: () -> Unit,
        choose: (Double, Double) -> Unit, showCredit: () -> Unit) {
        var fit by remember { mutableIntStateOf(0) }
        val fixes by remember { history.mapFixes(start, end) }.collectAsState(initial = emptyList())
        var viewer by remember { mutableStateOf<RouteMapView?>(null) }
        if (picking) {
            Text(stringResource(R.string.place_pick_hint), Modifier.padding(horizontal = 16.dp))
            Row {
                TextButton(enabled = viewer != null, onClick = {
                    viewer?.model?.mapViewPosition?.center?.let {
                        choose(it.latitude, it.longitude)
                    }
                }) { Text(stringResource(R.string.place_use_center)) }
                TextButton(onClick = cancel) { Text(stringResource(R.string.cancel)) }
            }
        } else TextButton(onClick = { fit++ }) { Text(stringResource(R.string.map_fit)) }
        Text(stringResource(R.string.map_count, fixes.size, zone.id), Modifier.padding(horizontal = 16.dp))
        val withRegion = region.installed && !trackOnly
        key(region.generation, withRegion) {
            var unreadable by remember { mutableStateOf(false) }
            if (!withRegion || unreadable) Text(stringResource(if (unreadable) R.string.map_invalid
                else R.string.map_track_only), Modifier.padding(horizontal = 16.dp))
            Box(Modifier.fillMaxWidth().weight(1f)) {
                AndroidView(factory = { context ->
                    RouteMapView(context, region.file.takeIf { withRegion }).also {
                        unreadable = it.unreadableRegion; viewer = it
                    }
                }, modifier = Modifier.fillMaxSize().clipToBounds(), onRelease = { it.destroyAll() },
                    update = { it.displayPlaces(places); it.display(fixes, fit) })
                if (picking) androidx.compose.foundation.Canvas(Modifier.size(24.dp).align(Alignment.Center)) {
                    val white = androidx.compose.ui.graphics.Color.White
                    val black = androidx.compose.ui.graphics.Color.Black
                    for ((color, width) in listOf(white to 4.dp, black to 2.dp)) {
                        drawLine(color, center.copy(x = 0f), center.copy(x = size.width), width.toPx())
                        drawLine(color, center.copy(y = 0f), center.copy(y = size.height), width.toPx())
                    }
                }
            }
        }
        if (withRegion) TextButton(onClick = showCredit) {
            Text(stringResource(R.string.map_credit))
        }
    }
}
