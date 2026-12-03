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
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import java.time.LocalDate
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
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
        var fit by remember { mutableIntStateOf(0) }
        var linkFailed by remember { mutableStateOf(false) }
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
                val fixes by remember {
                    history.mapFixes(day.atStartOfDay(zone).toInstant().toEpochMilli(),
                        day.plusDays(1).atStartOfDay(zone).toInstant().toEpochMilli())
                }.collectAsState(initial = emptyList())
                Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                    TextButton(onClick = {
                        DatePickerDialog(this@RouteMapActivity, { _, year, month, date ->
                            epochDay = LocalDate.of(year, month + 1, date).toEpochDay()
                        }, day.year, day.monthValue - 1, day.dayOfMonth).show()
                    }) { Text(day.format(DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM))) }
                    TextButton(onClick = { fit++ }) { Text(stringResource(R.string.map_fit)) }
                }
                Text(stringResource(R.string.map_count, fixes.size, zone.id), Modifier.padding(horizontal = 16.dp))
                val withRegion = region.installed && !trackOnly
                key(region.generation, withRegion) {
                    var unreadable by remember { mutableStateOf(false) }
                    if (!withRegion || unreadable) Text(stringResource(if (unreadable) R.string.map_invalid
                        else R.string.map_track_only), Modifier.padding(horizontal = 16.dp))
                    AndroidView(factory = { context ->
                        RouteMapView(context, region.file.takeIf { withRegion }).also { unreadable = it.unreadableRegion }
                    }, modifier = Modifier.fillMaxWidth().weight(1f).clipToBounds(), onRelease = { it.destroyAll() },
                        update = { it.display(fixes, fit) })
                }
                if (withRegion) TextButton(onClick = { openLink("https://www.openstreetmap.org/copyright") }) {
                    Text(stringResource(R.string.map_credit))
                }
            }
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
}
