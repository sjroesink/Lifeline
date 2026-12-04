package ink.roes.lifeline

import android.database.SQLException
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.flowOn
import kotlinx.coroutines.launch

internal fun routeTime(ms: Long, start: Long, end: Long, zone: ZoneId): String {
    val local = Instant.ofEpochMilli(ms).atZone(zone)
    val formatter = if (ms in start until end) DateTimeFormatter.ofLocalizedTime(FormatStyle.SHORT)
        else DateTimeFormatter.ofLocalizedDateTime(FormatStyle.SHORT)
    val time = formatter.format(local)
    return if (zone.rules.getValidOffsets(local.toLocalDateTime()).size > 1) "$time ${local.offset}" else time
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun PlacePanel(
    history: RouteHistory,
    places: List<NamedPlace>,
    start: Long,
    end: Long,
    zone: ZoneId,
    add: () -> Unit,
    edit: (NamedPlace) -> Unit,
) {
    var travel by rememberSaveable { mutableStateOf(false) }

    Column(modifier = Modifier.fillMaxSize()) {
        SingleChoiceSegmentedButtonRow(
            modifier = Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp),
        ) {
            SegmentedButton(
                selected = !travel,
                onClick = { travel = false },
                shape = SegmentedButtonDefaults.itemShape(0, 2),
                label = { Text(stringResource(R.string.place_visits)) },
            )
            SegmentedButton(
                selected = travel,
                onClick = { travel = true },
                shape = SegmentedButtonDefaults.itemShape(1, 2),
                label = { Text(stringResource(R.string.travel_trips)) },
            )
        }

        if (travel) {
            TravelPanel(history, start, end, zone)
            return
        }

        val day by remember(start, end, history) {
            combine(history.mapFixes(start - VISIT_MARGIN_MS, end + VISIT_MARGIN_MS), history.places()) { fixes, definitions ->
                deriveVisits(fixes, definitions, start, end)
            }.flowOn(Dispatchers.Default)
        }.collectAsState(initial = null)
        fun format(ms: Long) = routeTime(ms, start, end, zone)

        LazyColumn(
            modifier = Modifier.fillMaxSize(),
            contentPadding = PaddingValues(16.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            item {
                Text(
                    stringResource(R.string.visit_help),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
            val result = day
            if (result != null && places.isNotEmpty()) {
                if (result.visits.isEmpty()) {
                    item {
                        LifelineCard(
                            modifier = Modifier.fillMaxWidth(),
                            containerColor = MaterialTheme.colorScheme.surfaceContainerLow,
                        ) {
                            Text(
                                stringResource(R.string.visit_empty),
                                style = MaterialTheme.typography.bodyMedium,
                                color = MaterialTheme.colorScheme.onSurfaceVariant,
                                modifier = Modifier.padding(16.dp),
                            )
                        }
                    }
                }
                if (result.uncertainFixes > 0) {
                    item {
                        StatusBadge(
                            text = stringResource(R.string.visit_uncertain, result.uncertainFixes),
                            tone = StatusTone.Warning,
                        )
                    }
                }
                items(result.visits) { visit ->
                    LifelineCard(modifier = Modifier.fillMaxWidth()) {
                        Row(
                            modifier = Modifier.padding(14.dp),
                            verticalAlignment = Alignment.Top,
                            horizontalArrangement = Arrangement.spacedBy(12.dp),
                        ) {
                            TintedIconBadge(R.drawable.ic_place, size = 38.dp, iconSize = 19.dp)
                            Column(verticalArrangement = Arrangement.spacedBy(3.dp)) {
                                Text(visit.place.name, style = MaterialTheme.typography.titleMedium)
                                Text(
                                    if (visit.first == visit.last) stringResource(R.string.visit_single, format(visit.first))
                                    else stringResource(
                                        R.string.visit_span,
                                        format(visit.first),
                                        format(visit.last),
                                        (visit.last - visit.first) / 60000,
                                    ),
                                    style = MaterialTheme.typography.bodyMedium,
                                )
                                Text(
                                    visit.arrivalAfter?.let { stringResource(R.string.visit_arrival, format(it), format(visit.first)) }
                                        ?: stringResource(R.string.visit_arrival_unknown),
                                    style = MaterialTheme.typography.bodySmall,
                                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                                )
                                Text(
                                    visit.departureBy?.let { stringResource(R.string.visit_departure, format(visit.last), format(it)) }
                                        ?: stringResource(R.string.visit_departure_unknown),
                                    style = MaterialTheme.typography.bodySmall,
                                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                                )
                            }
                        }
                    }
                }
            }
            item {
                Spacer(Modifier.height(6.dp))
                SectionHeader(
                    title = stringResource(R.string.place_names),
                    actionLabel = stringResource(R.string.place_add),
                    onAction = add,
                )
            }
            items(places, key = { it.id }) { place ->
                LifelineCard(modifier = Modifier.fillMaxWidth(), onClick = { edit(place) }) {
                    Row(
                        modifier = Modifier.fillMaxWidth().padding(horizontal = 14.dp, vertical = 12.dp),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.SpaceBetween,
                    ) {
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(10.dp),
                        ) {
                            Icon(
                                painterResource(R.drawable.ic_place),
                                contentDescription = null,
                                tint = MaterialTheme.colorScheme.primary,
                                modifier = Modifier.size(18.dp),
                            )
                            Text(
                                stringResource(R.string.place_edit_item, place.name, place.radiusMeters),
                                style = MaterialTheme.typography.bodyMedium,
                            )
                        }
                        Icon(
                            painterResource(R.drawable.ic_edit),
                            contentDescription = null,
                            tint = MaterialTheme.colorScheme.onSurfaceVariant,
                            modifier = Modifier.size(16.dp),
                        )
                    }
                }
            }
        }
    }
}

@Composable
internal fun PlaceEditor(history: RouteHistory, place: NamedPlace, dismiss: () -> Unit) {
    var name by rememberSaveable { mutableStateOf(place.name) }
    var radius by rememberSaveable { mutableStateOf(place.radiusMeters.toString()) }
    var removing by rememberSaveable { mutableStateOf(false) }
    var saving by remember { mutableStateOf(false) }
    var failed by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()
    val meters = radius.toIntOrNull()

    fun submit() {
        if (saving) return
        saving = true
        scope.launch {
            try {
                if (removing) history.deletePlace(place.id)
                else history.savePlace(place.copy(name = name, radiusMeters = requireNotNull(meters)))
                dismiss()
            } catch (_: SQLException) {
                failed = true
            } finally {
                saving = false
            }
        }
    }

    AlertDialog(
        onDismissRequest = { if (!saving) dismiss() },
        title = { Text(stringResource(if (removing) R.string.place_remove else R.string.place_details)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                if (removing) {
                    Text(stringResource(R.string.place_remove_detail, place.name))
                } else {
                    OutlinedTextField(
                        value = name,
                        onValueChange = { name = it },
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth(),
                        label = { Text(stringResource(R.string.place_name)) },
                    )
                    OutlinedTextField(
                        value = radius,
                        onValueChange = { radius = it },
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth(),
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                        label = { Text(stringResource(R.string.place_radius)) },
                    )
                    if (place.name.isNotEmpty()) {
                        TextButton(
                            onClick = { removing = true },
                            colors = ButtonDefaults.textButtonColors(contentColor = MaterialTheme.colorScheme.error),
                        ) {
                            Icon(painterResource(R.drawable.ic_delete), contentDescription = null, modifier = Modifier.size(16.dp))
                            Spacer(Modifier.width(6.dp))
                            Text(stringResource(R.string.place_remove))
                        }
                    }
                }
                if (failed) {
                    Text(
                        stringResource(R.string.route_storage_error),
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.error,
                    )
                }
            }
        },
        confirmButton = {
            Button(
                enabled = !saving && (removing || (name.isNotBlank() && meters != null && meters in 1..100000)),
                onClick = ::submit,
                colors = if (removing) ButtonDefaults.buttonColors(containerColor = MaterialTheme.colorScheme.error)
                    else ButtonDefaults.buttonColors(),
            ) {
                Text(stringResource(if (removing) R.string.place_remove else R.string.place_save))
            }
        },
        dismissButton = {
            TextButton(enabled = !saving, onClick = dismiss) {
                Text(stringResource(R.string.cancel))
            }
        },
    )
}
