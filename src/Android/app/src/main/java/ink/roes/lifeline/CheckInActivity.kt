package ink.roes.lifeline

import android.app.DatePickerDialog
import android.database.SQLException
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.serialization.json.Json
import org.json.JSONObject

class CheckInActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        val queue = JournalDatabase.open(this).queue()
        setContent {
            LifelineTheme {
                val snackbar = remember { SnackbarHostState() }
                val scope = rememberCoroutineScope()
                Scaffold(
                    containerColor = MaterialTheme.colorScheme.background,
                    snackbarHost = { SnackbarHost(snackbar) },
                ) { padding ->
                    Box(Modifier.fillMaxSize().padding(padding)) {
                        CheckInScreen(
                            queue = queue,
                            showBack = true,
                            onBack = { finish() },
                            onMessage = { text -> scope.launch { snackbar.showSnackbar(text) } },
                        )
                    }
                }
            }
        }
    }
}

@Composable
internal fun CheckInScreen(
    queue: JournalQueue,
    showBack: Boolean = false,
    onBack: (() -> Unit)? = null,
    onMessage: (String) -> Unit = {},
) {
    val context = LocalContext.current
    val zone = ZoneId.systemDefault()
    val today = LocalDate.now(zone)
    var epochDay by rememberSaveable { mutableLongStateOf(today.toEpochDay()) }
    val day = LocalDate.ofEpochDay(epochDay)
    val from = day.atStartOfDay(zone).toInstant()
    val until = day.plusDays(1).atStartOfDay(zone).toInstant()
    val store = remember(context) { Favorites(context.applicationContext) }
    fun checkInTypes() = store.types().filter { it.key in listOf("energy", "mood", "headache") }
    var types by remember { mutableStateOf(checkInTypes()) }

    LaunchedEffect(Unit) {
        if (PhoneConnection(context).isPaired) {
            try {
                withContext(Dispatchers.IO) { store.refreshTypes() }
                types = checkInTypes()
            } catch (cancelled: kotlinx.coroutines.CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                // Keep the last usable definitions when refresh fails.
            }
        }
    }

    val entries by key(day, zone) {
        remember { queue.checkIns(from.toEpochMilli(), until.toEpochMilli()) }.collectAsState(initial = emptyList())
    }
    var create by rememberSaveable { mutableStateOf<String?>(null) }
    var ending by rememberSaveable { mutableStateOf<String?>(null) }
    var busy by remember { mutableStateOf(false) }
    var dialogNotice by remember { mutableIntStateOf(0) }
    val scope = rememberCoroutineScope()

    fun save(write: suspend () -> Boolean) {
        if (busy) return
        busy = true
        scope.launch {
            try {
                if (write()) {
                    create = null
                    ending = null
                    dialogNotice = 0
                    onMessage(context.getString(R.string.saved))
                    JournalUpload.schedule(context)
                } else {
                    dialogNotice = R.string.correction_stale
                }
            } catch (_: SQLException) {
                dialogNotice = R.string.save_failed
            } finally {
                busy = false
            }
        }
    }

    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(horizontal = 18.dp, vertical = 16.dp),
        verticalArrangement = Arrangement.spacedBy(14.dp),
    ) {
        item {
            Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    if (showBack && onBack != null) {
                        IconButton(onClick = onBack) {
                            Icon(painterResource(R.drawable.ic_arrow_back), contentDescription = stringResource(R.string.map_back))
                        }
                    }
                    Column(modifier = Modifier.weight(1f)) {
                        Text(stringResource(R.string.checkin_day), style = MaterialTheme.typography.headlineMedium)
                        Text(
                            stringResource(R.string.checkin_local, zone.id),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                    if (day != today) {
                        FilledTonalButton(
                            onClick = { epochDay = today.toEpochDay() },
                            contentPadding = PaddingValues(horizontal = 12.dp, vertical = 6.dp),
                        ) {
                            Text(stringResource(R.string.checkin_today_shortcut), style = MaterialTheme.typography.labelMedium)
                        }
                    }
                }

                // Date navigation pill bar
                LifelineCard(
                    modifier = Modifier.fillMaxWidth(),
                    containerColor = MaterialTheme.colorScheme.surface,
                ) {
                    Row(
                        modifier = Modifier.fillMaxWidth().padding(horizontal = 6.dp, vertical = 4.dp),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.SpaceBetween,
                    ) {
                        IconButton(onClick = { epochDay -= 1 }) {
                            Icon(
                                painterResource(R.drawable.ic_chevron_left),
                                contentDescription = stringResource(R.string.checkin_previous_day),
                            )
                        }
                        TextButton(onClick = {
                            DatePickerDialog(
                                context,
                                { _, y, m, d -> epochDay = LocalDate.of(y, m + 1, d).toEpochDay() },
                                day.year,
                                day.monthValue - 1,
                                day.dayOfMonth,
                            ).show()
                        }) {
                            Icon(painterResource(R.drawable.ic_calendar), contentDescription = null, modifier = Modifier.size(16.dp))
                            Spacer(Modifier.width(8.dp))
                            Text(
                                day.format(DateTimeFormatter.ofLocalizedDate(FormatStyle.FULL)),
                                style = MaterialTheme.typography.titleSmall,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis,
                            )
                        }
                        IconButton(onClick = { epochDay += 1 }) {
                            Icon(
                                painterResource(R.drawable.ic_chevron_right),
                                contentDescription = stringResource(R.string.checkin_next_day),
                            )
                        }
                    }
                }

                // Quick Check-in type buttons
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    for (type in types) {
                        LifelineCard(
                            modifier = Modifier.weight(1f),
                            containerColor = MaterialTheme.colorScheme.primaryContainer.copy(alpha = 0.55f),
                            borderColor = MaterialTheme.colorScheme.primary.copy(alpha = 0.18f),
                            onClick = { create = type.key; dialogNotice = 0 },
                        ) {
                            Column(
                                modifier = Modifier.fillMaxWidth().padding(vertical = 14.dp, horizontal = 8.dp),
                                horizontalAlignment = Alignment.CenterHorizontally,
                                verticalArrangement = Arrangement.spacedBy(8.dp),
                            ) {
                                TintedIconBadge(
                                    iconRes = iconForEntryType(type.key),
                                    size = 38.dp,
                                    iconSize = 19.dp,
                                    containerColor = MaterialTheme.colorScheme.surface,
                                    tint = MaterialTheme.colorScheme.primary,
                                )
                                Text(
                                    type.label,
                                    style = MaterialTheme.typography.labelLarge,
                                    color = MaterialTheme.colorScheme.onPrimaryContainer,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis,
                                )
                            }
                        }
                    }
                }
            }
        }

        if (entries.isEmpty()) {
            item {
                LifelineCard(
                    modifier = Modifier.fillMaxWidth(),
                    containerColor = MaterialTheme.colorScheme.surfaceContainerLow,
                ) {
                    Column(
                        modifier = Modifier.fillMaxWidth().padding(20.dp),
                        horizontalAlignment = Alignment.CenterHorizontally,
                        verticalArrangement = Arrangement.spacedBy(6.dp),
                    ) {
                        TintedIconBadge(R.drawable.ic_journal, size = 44.dp, iconSize = 22.dp)
                        Text(stringResource(R.string.checkin_empty), style = MaterialTheme.typography.titleMedium)
                        Text(
                            stringResource(R.string.checkin_quick_subtitle),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                }
            }
        } else {
            items(entries, key = { it.id }) { entry ->
                val schema = remember(entry.schemaJson, types) {
                    entry.schemaJson?.let { Json.decodeFromString<FavoriteType>(it) }
                        ?: types.find { it.key == entry.type && it.version == entry.typeVersion }
                }
                val isOpenEpisode = entry.episodeUntilMs == OPEN_EPISODE
                val canEditEnd = schema?.fields?.any { it.key == "end" && it.kind == "time" } == true &&
                    entry.syncState != "rejected" && entry.correctionState !in listOf("pending", "conflict")

                LifelineCard(
                    modifier = Modifier.fillMaxWidth(),
                    borderColor = if (isOpenEpisode) MaterialTheme.colorScheme.tertiary.copy(alpha = 0.6f)
                        else MaterialTheme.colorScheme.outlineVariant,
                ) {
                    Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        if (isOpenEpisode) {
                            StatusBadge(
                                text = stringResource(R.string.checkin_active_episode),
                                tone = StatusTone.Warning,
                                iconRes = R.drawable.ic_clock,
                            )
                        }
                        RecentEntry(
                            entry = entry,
                            type = schema,
                            summary = { CheckInSummary(entry, schema, zone) },
                            extraActions = if (canEditEnd) {
                                {
                                    if (isOpenEpisode) {
                                        FilledTonalButton(
                                            onClick = { ending = entry.id; dialogNotice = 0 },
                                            contentPadding = PaddingValues(horizontal = 12.dp, vertical = 4.dp),
                                        ) {
                                            Text(stringResource(R.string.checkin_finish), style = MaterialTheme.typography.labelMedium)
                                        }
                                    } else {
                                        TextButton(
                                            onClick = { ending = entry.id; dialogNotice = 0 },
                                            contentPadding = PaddingValues(horizontal = 10.dp, vertical = 4.dp),
                                        ) {
                                            Text(
                                                stringResource(
                                                    if (entry.episodeUntilMs == null) R.string.checkin_finish
                                                    else R.string.checkin_change_end
                                                )
                                            )
                                        }
                                    }
                                }
                            } else null,
                            onDelete = {
                                scope.launch {
                                    if (busy) return@launch
                                    busy = true
                                    try {
                                        val deleted = queue.requestDelete(entry.id, entry.serverVersion)
                                        if (deleted == 1) {
                                            val msg = if (entry.syncState == "sent") R.string.entry_delete_queued
                                                else R.string.entry_deleted
                                            onMessage(context.getString(msg))
                                            if (entry.syncState == "sent") JournalUpload.schedule(context)
                                        } else {
                                            onMessage(context.getString(R.string.correction_stale))
                                        }
                                    } catch (_: SQLException) {
                                        onMessage(context.getString(R.string.save_failed))
                                    } finally {
                                        busy = false
                                    }
                                }
                            },
                            onCorrect = { at, values ->
                                save { queue.correct(entry.id, entry.serverVersion, at, values) == 1 }
                            },
                        )
                    }
                }
            }
        }
    }

    types.find { it.key == create }?.let { type ->
        CheckInForm(
            type = type,
            day = day,
            zone = zone,
            busy = busy,
            notice = dialogNotice,
            cancel = { create = null; dialogNotice = 0 },
        ) { entry ->
            save { queue.insert(entry); true }
        }
    }

    entries.find { it.id == ending }?.let { entry ->
        val entryZone = ZoneId.of(entry.zone)
        val start = Instant.parse(entry.editedAt ?: entry.observedAt)
        val initial = rememberSaveable(entry.id) {
            entry.episodeUntilMs?.takeUnless { it == OPEN_EPISODE }
                ?: maxOf(System.currentTimeMillis(), start.toEpochMilli() + 60000)
        }
        var selectedFinish by remember(entry.id) { mutableStateOf<Instant?>(Instant.ofEpochMilli(initial)) }
        AlertDialog(
            onDismissRequest = { if (!busy) ending = null },
            title = { Text(stringResource(R.string.checkin_end)) },
            text = {
                Column(
                    modifier = Modifier.fillMaxWidth().verticalScroll(rememberScrollState()),
                    verticalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    selectedFinish = JournalMoment(Instant.ofEpochMilli(initial).atZone(entryZone))?.let(Instant::parse)
                    if (selectedFinish != null && selectedFinish!! <= start) {
                        Text(
                            stringResource(R.string.checkin_end_order),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.error,
                        )
                    }
                    if (dialogNotice != 0) {
                        Text(
                            stringResource(dialogNotice),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.error,
                        )
                    }
                    if (entry.episodeUntilMs != null && entry.episodeUntilMs != OPEN_EPISODE) {
                        TextButton(
                            enabled = !busy,
                            onClick = {
                                val values = JSONObject(entry.editedValues ?: entry.valuesJson).apply { remove("end") }
                                save { queue.correct(entry.id, entry.serverVersion, start.toString(), values.toString()) == 1 }
                            },
                            colors = ButtonDefaults.textButtonColors(contentColor = MaterialTheme.colorScheme.error),
                        ) {
                            Text(stringResource(R.string.checkin_clear_end))
                        }
                    }
                }
            },
            confirmButton = {
                Button(
                    enabled = !busy && selectedFinish != null && selectedFinish!! > start,
                    onClick = {
                        val finish = requireNotNull(selectedFinish)
                        val values = JSONObject(entry.editedValues ?: entry.valuesJson).put("end", finish.toString())
                        save { queue.correct(entry.id, entry.serverVersion, start.toString(), values.toString()) == 1 }
                    },
                ) {
                    Text(stringResource(R.string.save_correction))
                }
            },
            dismissButton = {
                TextButton(enabled = !busy, onClick = { ending = null }) {
                    Text(stringResource(R.string.cancel))
                }
            },
        )
    }
}

@Composable
private fun CheckInSummary(entry: PendingEntry, type: FavoriteType?, zone: ZoneId) {
    val start = Instant.parse(entry.editedAt ?: entry.observedAt)
    val time = DateTimeFormatter.ofLocalizedDateTime(FormatStyle.SHORT).withZone(zone)
    val values = JSONObject(entry.editedValues ?: entry.valuesJson)
    val rating = if (entry.type == "headache") values.optString("severity")
        else stringResource(R.string.checkin_score, values.optInt("score"))
    Text(
        listOf(type?.label ?: entry.type, rating).joinToString(" · "),
        style = MaterialTheme.typography.titleMedium,
    )
    val end = entry.episodeUntilMs
    Text(
        when (end) {
            null -> if (values.isNull("end")) time.format(start)
                else stringResource(R.string.checkin_legacy_end, time.format(start), values.optString("end"))
            OPEN_EPISODE -> stringResource(R.string.checkin_open, time.format(start))
            else -> stringResource(
                R.string.checkin_span,
                time.format(start),
                time.format(Instant.ofEpochMilli(end)),
                (end - start.toEpochMilli()) / 60000,
            )
        },
        style = MaterialTheme.typography.bodySmall,
        color = MaterialTheme.colorScheme.onSurfaceVariant,
    )
}

@Composable
private fun CheckInForm(
    type: FavoriteType,
    day: LocalDate,
    zone: ZoneId,
    busy: Boolean,
    notice: Int,
    cancel: () -> Unit,
    save: (PendingEntry) -> Unit,
) {
    val seed = rememberSaveable(type.key, day) {
        val now = Instant.ofEpochMilli(System.currentTimeMillis()).atZone(zone)
        now.with(day).toInstant().toEpochMilli()
    }
    val start = Instant.ofEpochMilli(seed).atZone(zone)
    var value by rememberSaveable(type.key) { mutableStateOf("") }
    var editStart by rememberSaveable(type.key, day) { mutableStateOf(day != LocalDate.now(zone)) }
    var setEnd by rememberSaveable(type.key) { mutableStateOf(false) }
    val options = if (type.key == "headache") type.fields.single { it.key == "severity" }.options.orEmpty()
        else (1..5).map { it.toString() }
    var resolvedAt by remember(seed) { mutableStateOf<Instant?>(start.toInstant()) }
    var resolvedEnd by remember(seed) { mutableStateOf<Instant?>(null) }

    val ordered = !setEnd || (resolvedAt != null && resolvedEnd != null && resolvedEnd!! > resolvedAt!!)

    AlertDialog(
        onDismissRequest = { if (!busy) cancel() },
        title = {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                TintedIconBadge(iconForEntryType(type.key), size = 34.dp, iconSize = 18.dp)
                Text(type.label, style = MaterialTheme.typography.titleLarge)
            }
        },
        text = {
            Column(
                modifier = Modifier.fillMaxWidth().verticalScroll(rememberScrollState()),
                verticalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                if (type.key != "headache") {
                    Text(
                        stringResource(R.string.checkin_score_label),
                        style = MaterialTheme.typography.labelLarge,
                    )
                }
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    for (option in options) {
                        FilterChip(
                            selected = value == option,
                            onClick = { value = option },
                            label = { Text(option) },
                        )
                    }
                }

                if (!editStart) {
                    OutlinedButton(
                        onClick = { editStart = true },
                        shape = MaterialTheme.shapes.small,
                    ) {
                        Icon(painterResource(R.drawable.ic_clock), contentDescription = null, modifier = Modifier.size(16.dp))
                        Spacer(Modifier.width(6.dp))
                        Text(stringResource(R.string.checkin_start))
                    }
                    resolvedAt = start.toInstant()
                } else {
                    resolvedAt = JournalMoment(start)?.let(Instant::parse)
                }

                if (type.fields.any { it.key == "end" && it.kind == "time" }) {
                    FilterChip(
                        selected = setEnd,
                        onClick = { setEnd = !setEnd },
                        label = { Text(stringResource(R.string.checkin_known_end)) },
                    )
                }

                resolvedEnd = if (setEnd) JournalMoment(start.plusMinutes(30))?.let(Instant::parse) else null

                if (setEnd && !ordered) {
                    Text(
                        stringResource(R.string.checkin_end_order),
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.error,
                    )
                }
                if (notice != 0) {
                    Text(
                        stringResource(notice),
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.error,
                    )
                }
            }
        },
        confirmButton = {
            Button(
                enabled = !busy && value.isNotEmpty() && resolvedAt != null && ordered,
                onClick = { save(newCheckIn(type, value, requireNotNull(resolvedAt), resolvedEnd, zone)) },
            ) {
                Text(stringResource(R.string.checkin_save))
            }
        },
        dismissButton = {
            TextButton(enabled = !busy, onClick = cancel) {
                Text(stringResource(R.string.cancel))
            }
        },
    )
}
