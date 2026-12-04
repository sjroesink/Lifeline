package ink.roes.lifeline

import android.database.SQLException
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import java.time.ZoneId
import kotlin.math.roundToInt
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.flowOn
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.launch

@Composable
internal fun TravelPanel(history: RouteHistory, start: Long, end: Long, zone: ZoneId) {
    val app = LocalContext.current.applicationContext
    val spans by remember(start, end) {
        history.mapFixes(start - VISIT_MARGIN_MS, end + VISIT_MARGIN_MS)
            .map { deriveTrips(it, start, end) }.flowOn(Dispatchers.Default)
    }.collectAsState(initial = null)
    val scope = rememberCoroutineScope()
    var selected by remember(start, end) { mutableStateOf<TripSpan?>(null) }
    var saving by remember { mutableStateOf(false) }
    var notice by remember { mutableIntStateOf(0) }

    fun format(at: Long) = routeTime(at, start, end, zone)
    fun save(trip: TripSpan, choice: TravelMode?, selection: IntRange) {
        if (saving) return
        saving = true
        scope.launch {
            try {
                notice = if (correctTrip(JournalDatabase.open(app), trip, start, end, choice, selection)) 0
                    else R.string.travel_changed
                selected = null
            } catch (_: SQLException) {
                notice = R.string.route_storage_error
                selected = null
            } finally {
                saving = false
            }
        }
    }

    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(16.dp),
        verticalArrangement = Arrangement.spacedBy(10.dp),
    ) {
        item {
            Text(
                stringResource(R.string.travel_explanation),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        if (notice != 0) {
            item {
                val (bg, fg) = statusColors(StatusTone.Warning)
                Surface(color = bg, shape = MaterialTheme.shapes.small, modifier = Modifier.fillMaxWidth()) {
                    Text(
                        stringResource(notice),
                        style = MaterialTheme.typography.bodySmall,
                        color = fg,
                        modifier = Modifier.padding(10.dp),
                    )
                }
            }
        }
        if (spans?.isEmpty() == true) {
            item {
                LifelineCard(
                    modifier = Modifier.fillMaxWidth(),
                    containerColor = MaterialTheme.colorScheme.surfaceContainerLow,
                ) {
                    Text(
                        stringResource(R.string.travel_empty),
                        style = MaterialTheme.typography.bodyMedium,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                        modifier = Modifier.padding(16.dp),
                    )
                }
            }
        }
        items(spans.orEmpty()) { trip ->
            LifelineCard(modifier = Modifier.fillMaxWidth()) {
                Row(
                    modifier = Modifier.fillMaxWidth().padding(14.dp),
                    verticalAlignment = Alignment.Top,
                    horizontalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    TintedIconBadge(iconForTravelMode(trip.mode), size = 38.dp, iconSize = 19.dp)
                    Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(3.dp)) {
                        Text(stringResource(trip.mode.label), style = MaterialTheme.typography.titleMedium)
                        Text(
                            stringResource(
                                R.string.travel_times,
                                format(trip.start),
                                format(trip.end),
                                (trip.end - trip.start) / 60000,
                            ),
                            style = MaterialTheme.typography.bodyMedium,
                        )
                        Text(
                            if (trip.manual) stringResource(R.string.travel_manual)
                            else stringResource(R.string.travel_estimate, TRAVEL_ESTIMATE_VERSION),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                    TextButton(onClick = { selected = trip }) {
                        Text(stringResource(R.string.edit_short))
                    }
                }
            }
        }
    }

    selected?.let { trip ->
        var selection by remember(trip) { mutableStateOf(trip.edges.indices) }
        AlertDialog(
            onDismissRequest = { if (!saving) selected = null },
            title = { Text(stringResource(R.string.travel_correct)) },
            text = {
                Column(
                    modifier = Modifier.fillMaxWidth().verticalScroll(rememberScrollState()),
                    verticalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    Text(
                        stringResource(
                            R.string.travel_correction_range,
                            format(trip.edges[selection.first].start),
                            format(trip.edges[selection.last].end),
                        ),
                        style = MaterialTheme.typography.bodySmall,
                    )
                    if (trip.edges.size > 1) {
                        Text(
                            stringResource(R.string.travel_transfer),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                        RangeSlider(
                            value = selection.first.toFloat()..selection.last.toFloat(),
                            onValueChange = { selection = it.start.roundToInt()..it.endInclusive.roundToInt() },
                            valueRange = 0f..trip.edges.lastIndex.toFloat(),
                            enabled = !saving,
                        )
                    }
                    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                        for (choice in TravelMode.entries.filter { it != TravelMode.UNKNOWN }) {
                            OutlinedButton(
                                enabled = !saving,
                                onClick = { save(trip, choice, selection) },
                                modifier = Modifier.fillMaxWidth(),
                                shape = MaterialTheme.shapes.small,
                            ) {
                                Icon(
                                    painterResource(iconForTravelMode(choice)),
                                    contentDescription = null,
                                    modifier = Modifier.size(16.dp),
                                )
                                Spacer(Modifier.width(8.dp))
                                Text(stringResource(choice.label))
                            }
                        }
                    }
                    if (trip.manual) {
                        TextButton(
                            enabled = !saving,
                            onClick = { save(trip, null, selection) },
                            modifier = Modifier.fillMaxWidth(),
                        ) {
                            Text(stringResource(R.string.travel_reset))
                        }
                    }
                }
            },
            confirmButton = {
                TextButton(enabled = !saving, onClick = { selected = null }) {
                    Text(stringResource(R.string.cancel))
                }
            },
        )
    }
}
