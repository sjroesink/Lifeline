package ink.roes.lifeline

import android.app.DatePickerDialog
import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.text.format.Formatter
import androidx.activity.ComponentActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.activity.viewModels
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.painterResource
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
    companion object {
        private const val EXTRA_DAY = "ink.roes.lifeline.extra.ROUTE_DAY"
        private var graphicsInitialized = false

        internal fun forDay(context: Context, day: LocalDate): Intent =
            Intent(context, RouteMapActivity::class.java).putExtra(EXTRA_DAY, day.toEpochDay())
    }
    private val region by viewModels<OfflineRegion>()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        if (!graphicsInitialized) {
            AndroidGraphicFactory.createInstance(application)
            graphicsInitialized = true
        }
        val history = JournalDatabase.open(this).routes()
        setContent {
            LifelineTheme {
                Surface(modifier = Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
                    MapScreen(history)
                }
            }
        }
    }

    @OptIn(ExperimentalMaterial3Api::class)
    @Composable
    private fun MapScreen(history: RouteHistory) {
        val zone = ZoneId.systemDefault()
        var epochDay by rememberSaveable {
            mutableLongStateOf(intent.getLongExtra(EXTRA_DAY, LocalDate.now(zone).toEpochDay()))
        }
        val day = LocalDate.ofEpochDay(epochDay)
        var settings by rememberSaveable { mutableStateOf(false) }
        var server by rememberSaveable { mutableStateOf(false) }
        var localCalendar by rememberSaveable { mutableStateOf(false) }
        var exportRoute by rememberSaveable { mutableStateOf(false) }
        var exportServerDay by rememberSaveable { mutableStateOf(false) }
        var googleImport by rememberSaveable { mutableStateOf(false) }
        var serverRevision by remember { mutableIntStateOf(0) }
        var targetPlace by remember { mutableStateOf<PlaceSearchMatch?>(null) }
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

        Scaffold(
            containerColor = MaterialTheme.colorScheme.background,
            topBar = {
                TopAppBar(
                    title = { Text(stringResource(if (server) R.string.server_location_title else R.string.routes),
                        style = MaterialTheme.typography.titleLarge) },
                    navigationIcon = {
                        IconButton(onClick = { finish() }) {
                            Icon(painterResource(R.drawable.ic_arrow_back), contentDescription = stringResource(R.string.map_back))
                        }
                    },
                    actions = {
                        if (!server) IconButton(onClick = { localCalendar = true }) {
                            Icon(painterResource(R.drawable.ic_calendar), contentDescription = stringResource(R.string.route_local_calendar))
                        }
                        IconButton(onClick = { if (server) exportServerDay = true else exportRoute = true }) {
                            Icon(painterResource(R.drawable.ic_download), contentDescription = stringResource(
                                if (server) R.string.server_location_export_geojson else R.string.route_export_gpx))
                        }
                        TextButton(onClick = { settings = true }) {
                            Icon(painterResource(R.drawable.ic_map), contentDescription = null, modifier = Modifier.size(16.dp))
                            Spacer(Modifier.width(6.dp))
                            Text(stringResource(R.string.map_region))
                        }
                    },
                    colors = TopAppBarDefaults.topAppBarColors(containerColor = MaterialTheme.colorScheme.background),
                )
            },
        ) { padding ->
            Column(Modifier.fillMaxSize().padding(padding)) {
                SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 4.dp)) {
                    listOf(R.string.server_location_device_tab, R.string.server_location_server_tab).forEachIndexed { index, label ->
                        SegmentedButton(selected = server == (index == 1), onClick = {
                            server = index == 1
                            picking = false
                        }, shape = SegmentedButtonDefaults.itemShape(index, 2)) { Text(stringResource(label)) }
                    }
                }
                key(epochDay, zone) {
                    val start = day.atStartOfDay(zone).toInstant().toEpochMilli()
                    val end = day.plusDays(1).atStartOfDay(zone).toInstant().toEpochMilli()

                    Row(
                        modifier = Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 6.dp),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            IconButton(onClick = { epochDay -= 1 }) {
                                Icon(painterResource(R.drawable.ic_chevron_left), contentDescription = stringResource(R.string.checkin_previous_day))
                            }
                            TextButton(onClick = {
                                DatePickerDialog(
                                    this@RouteMapActivity,
                                    { _, year, month, date -> epochDay = LocalDate.of(year, month + 1, date).toEpochDay() },
                                    day.year,
                                    day.monthValue - 1,
                                    day.dayOfMonth,
                                ).show()
                            }) {
                                Text(day.format(DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM)))
                            }
                            IconButton(onClick = { epochDay += 1 }) {
                                Icon(painterResource(R.drawable.ic_chevron_right), contentDescription = stringResource(R.string.checkin_next_day))
                            }
                        }

                        if (!server) FilledTonalButton(
                            onClick = { visits = !visits; picking = false },
                            contentPadding = PaddingValues(horizontal = 12.dp, vertical = 6.dp),
                        ) {
                            Text(
                                stringResource(if (visits) R.string.place_show_map else R.string.route_insights),
                                style = MaterialTheme.typography.labelMedium,
                            )
                        }
                        if (server) TextButton(onClick = { googleImport = true }) {
                            Text(stringResource(R.string.google_import_action))
                        }
                    }

                    if (server) key(serverRevision) {
                        ServerLocationMap(day, lifecycle, region, trackOnly, targetPlace?.takeIf { it.day == day },
                            openPlace = { targetPlace = it; epochDay = it.day.toEpochDay() },
                            openDay = { targetPlace = null; epochDay = it.toEpochDay() }) {
                            openLink("https://www.openstreetmap.org/copyright")
                        }
                    } else if (visits) {
                        PlacePanel(
                            history = history,
                            places = places,
                            start = start,
                            end = end,
                            zone = zone,
                            add = { visits = false; picking = true },
                            edit = { editId = it.id },
                        )
                    } else {
                        DayMap(
                            history = history,
                            places = places,
                            start = start,
                            end = end,
                            zone = zone,
                            picking = picking,
                            trackOnly = trackOnly,
                            cancel = { picking = false; visits = true },
                            choose = { latitude, longitude ->
                                newLatitude = latitude
                                newLongitude = longitude
                                editId = UUID.randomUUID().toString()
                                picking = false
                                visits = true
                            },
                            showCredit = { openLink("https://www.openstreetmap.org/copyright") },
                        )
                    }
                }
            }
        }

        if (localCalendar && !server) LocalRouteCalendar(history, day, zone, openDay = {
            localCalendar = false
            epochDay = it.toEpochDay()
            picking = false
        }, dismiss = { localCalendar = false })

        if (exportRoute && !server) RouteGpxDialog(history, day, zone) { exportRoute = false }
        if (exportServerDay && server) ServerGeoJsonDialog(day) { exportServerDay = false }

        if (googleImport) GoogleTimelineImportDialog(dismiss = { googleImport = false }, openDay = {
            googleImport = false
            targetPlace = null
            epochDay = it.toEpochDay()
            serverRevision++
        })

        editId?.let { id ->
            val place = newLatitude?.let { NamedPlace(id, "", it, newLongitude, 100) } ?: places.find { it.id == id }
            if (place != null) key(id) { PlaceEditor(history, place, ::closeEditor) }
        }

        if (settings) {
            LaunchedEffect(Unit) { region.checkServer() }
            AlertDialog(
                onDismissRequest = { settings = false },
                title = { Text(stringResource(R.string.map_region)) },
                text = {
                    Column(
                        modifier = Modifier.fillMaxWidth().verticalScroll(rememberScrollState()),
                        verticalArrangement = Arrangement.spacedBy(10.dp),
                    ) {
                        Text(
                            stringResource(R.string.map_import_help),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                        when (val offer = region.serverOffer) {
                            is ServerLocationState.Data -> {
                                Text(stringResource(R.string.map_server_region, offer.report.name,
                                    Formatter.formatFileSize(this@RouteMapActivity, offer.report.sizeBytes)))
                                Button(enabled = !region.busy, onClick = {
                                    trackOnly = false
                                    region.download(offer.report)
                                }, modifier = Modifier.fillMaxWidth()) {
                                    Text(stringResource(R.string.map_download_server))
                                }
                            }
                            ServerLocationState.Unsupported -> Text(stringResource(R.string.map_server_no_region),
                                style = MaterialTheme.typography.bodySmall)
                            ServerLocationState.Unavailable -> Text(stringResource(R.string.map_server_check_failed),
                                style = MaterialTheme.typography.bodySmall)
                            else -> Unit
                        }
                        Button(
                            enabled = !region.busy,
                            onClick = { picker.launch(arrayOf("*/*")) },
                            modifier = Modifier.fillMaxWidth(),
                        ) {
                            Text(stringResource(R.string.map_import))
                        }
                        OutlinedButton(
                            onClick = { openLink("https://download.mapsforge.org/maps/v5/") },
                            modifier = Modifier.fillMaxWidth(),
                        ) {
                            Text(stringResource(R.string.map_download))
                        }
                        val percent = region.downloadPercent
                        if (percent != null) {
                            LinearProgressIndicator(progress = { percent / 100f }, modifier = Modifier.fillMaxWidth())
                            Text(stringResource(R.string.map_download_progress, percent), style = MaterialTheme.typography.bodySmall)
                            TextButton(onClick = region::cancelDownload) { Text(stringResource(R.string.cancel)) }
                        } else if (region.busy) Text(stringResource(R.string.map_copying), style = MaterialTheme.typography.bodySmall)
                        if (region.failed) Text(
                            stringResource(R.string.map_invalid),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.error,
                        )
                        if (region.downloadFailed) Text(
                            stringResource(R.string.map_download_failed),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.error,
                        )
                        if (region.installed) {
                            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                            TextButton(onClick = { trackOnly = !trackOnly }) {
                                Text(stringResource(if (trackOnly) R.string.map_show_region else R.string.map_hide_region))
                            }
                            TextButton(
                                enabled = !region.busy,
                                onClick = region::remove,
                                colors = ButtonDefaults.textButtonColors(contentColor = MaterialTheme.colorScheme.error),
                            ) {
                                Text(stringResource(R.string.map_remove))
                            }
                        }
                        TextButton(onClick = { openLink("https://github.com/mapsforge/mapsforge/tree/0.25.0#license") }) {
                            Text(stringResource(R.string.map_license))
                        }
                    }
                },
                confirmButton = {
                    TextButton(onClick = { settings = false }) { Text(stringResource(R.string.map_done)) }
                },
            )
        }

        if (linkFailed) {
            AlertDialog(
                onDismissRequest = { linkFailed = false },
                text = { Text(stringResource(R.string.map_browser_missing)) },
                confirmButton = {
                    TextButton(onClick = { linkFailed = false }) { Text(stringResource(R.string.map_done)) }
                },
            )
        }
    }

    @Composable
    private fun ColumnScope.DayMap(
        history: RouteHistory,
        places: List<NamedPlace>,
        start: Long,
        end: Long,
        zone: ZoneId,
        picking: Boolean,
        trackOnly: Boolean,
        cancel: () -> Unit,
        choose: (Double, Double) -> Unit,
        showCredit: () -> Unit,
    ) {
        var fit by remember { mutableIntStateOf(0) }
        val fixes by remember { history.mapFixes(start, end) }.collectAsState(initial = emptyList())
        var viewer by remember { mutableStateOf<RouteMapView?>(null) }
        val withRegion = region.installed && !trackOnly

        Row(
            modifier = Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 4.dp),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text(
                stringResource(R.string.map_count, fixes.size, zone.id),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            if (!picking) {
                TextButton(
                    onClick = { fit++ },
                    contentPadding = PaddingValues(horizontal = 8.dp, vertical = 2.dp),
                ) {
                    Text(stringResource(R.string.map_fit), style = MaterialTheme.typography.labelMedium)
                }
            }
        }

        key(region.generation, withRegion) {
            var unreadable by remember { mutableStateOf(false) }
            if (!withRegion || unreadable) {
                Text(
                    stringResource(if (unreadable) R.string.map_invalid else R.string.map_track_only),
                    style = MaterialTheme.typography.labelSmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.padding(horizontal = 16.dp, vertical = 2.dp),
                )
            }
            Box(Modifier.fillMaxWidth().weight(1f)) {
                AndroidView(
                    factory = { context ->
                        RouteMapView(context, region.file.takeIf { withRegion }).also {
                            unreadable = it.unreadableRegion
                            viewer = it
                        }
                    },
                    modifier = Modifier.fillMaxSize().clipToBounds(),
                    onRelease = { it.destroyAll() },
                    update = { it.displayPlaces(places); it.display(fixes, fit) },
                )

                if (picking) {
                    Canvas(Modifier.size(28.dp).align(Alignment.Center)) {
                        for ((color, width) in listOf(Color.White to 4.dp, Color(0xFF19392F) to 2.dp)) {
                            drawLine(color, center.copy(x = 0f), center.copy(x = size.width), width.toPx())
                            drawLine(color, center.copy(y = 0f), center.copy(y = size.height), width.toPx())
                        }
                    }

                    LifelineCard(
                        modifier = Modifier
                            .align(Alignment.BottomCenter)
                            .fillMaxWidth()
                            .padding(16.dp),
                        containerColor = MaterialTheme.colorScheme.surface.copy(alpha = 0.96f),
                    ) {
                        Column(
                            modifier = Modifier.padding(14.dp),
                            verticalArrangement = Arrangement.spacedBy(10.dp),
                        ) {
                            Text(
                                stringResource(R.string.place_pick_hint),
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant,
                            )
                            Row(
                                modifier = Modifier.fillMaxWidth(),
                                horizontalArrangement = Arrangement.spacedBy(8.dp),
                            ) {
                                OutlinedButton(onClick = cancel, modifier = Modifier.weight(1f)) {
                                    Text(stringResource(R.string.cancel))
                                }
                                Button(
                                    enabled = viewer != null,
                                    onClick = {
                                        viewer?.model?.mapViewPosition?.center?.let {
                                            choose(it.latitude, it.longitude)
                                        }
                                    },
                                    modifier = Modifier.weight(1f),
                                ) {
                                    Text(stringResource(R.string.place_use_center))
                                }
                            }
                        }
                    }
                } else if (withRegion) {
                    Surface(
                        onClick = showCredit,
                        color = MaterialTheme.colorScheme.surface.copy(alpha = 0.88f),
                        shape = CircleShape,
                        modifier = Modifier.align(Alignment.BottomEnd).padding(12.dp),
                    ) {
                        Text(
                            stringResource(R.string.map_credit),
                            style = MaterialTheme.typography.labelSmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                            modifier = Modifier.padding(horizontal = 10.dp, vertical = 4.dp),
                        )
                    }
                }
            }
        }
    }
}
