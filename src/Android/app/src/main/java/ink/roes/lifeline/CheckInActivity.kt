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
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import kotlinx.coroutines.launch
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.json.Json
import org.json.JSONObject

class CheckInActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        val queue = JournalDatabase.open(this).queue()
        setContent { MaterialTheme { Surface { DayScreen(queue) } } }
    }

    @Composable
    private fun DayScreen(queue: JournalQueue) {
        val zone = ZoneId.systemDefault()
        var epochDay by rememberSaveable { mutableLongStateOf(LocalDate.now(zone).toEpochDay()) }
        val day = LocalDate.ofEpochDay(epochDay)
        val from = day.atStartOfDay(zone).toInstant()
        val until = day.plusDays(1).atStartOfDay(zone).toInstant()
        val store = remember { Favorites(this) }
        fun checkInTypes() = store.types().filter { it.key in listOf("energy", "mood", "headache") }
        var types by remember { mutableStateOf(checkInTypes()) }
        LaunchedEffect(Unit) {
            if (PhoneConnection(this@CheckInActivity).isPaired) {
                try {
                    withContext(Dispatchers.IO) { store.refreshTypes() }
                    types = checkInTypes()
                } catch (cancelled: kotlinx.coroutines.CancellationException) { throw cancelled }
                catch (_: Exception) { /* Keep the last usable definitions when refresh fails. */ }
            }
        }
        val entries by key(day, zone) { remember { queue.checkIns(from.toEpochMilli(), until.toEpochMilli()) }
            .collectAsState(initial = emptyList()) }
        var create by rememberSaveable { mutableStateOf<String?>(null) }
        var ending by rememberSaveable { mutableStateOf<String?>(null) }
        var busy by remember { mutableStateOf(false) }
        var notice by remember { mutableIntStateOf(0) }
        val scope = rememberCoroutineScope()
        fun save(write: suspend () -> Boolean) {
            if (busy) return
            busy = true
            scope.launch {
                try {
                    if (write()) {
                        create = null
                        ending = null
                        notice = R.string.saved
                        JournalUpload.schedule(this@CheckInActivity)
                    } else notice = R.string.correction_stale
                } catch (_: SQLException) { notice = R.string.save_failed }
                finally { busy = false }
            }
        }
        Column(Modifier.fillMaxSize().safeDrawingPadding().padding(horizontal = 16.dp)) {
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                TextButton(onClick = { finish() }) { Text(stringResource(R.string.map_back)) }
                TextButton(onClick = {
                    DatePickerDialog(this@CheckInActivity, { _, y, m, d ->
                        epochDay = LocalDate.of(y, m + 1, d).toEpochDay(); notice = 0
                    }, day.year, day.monthValue - 1, day.dayOfMonth).show()
                }) { Text(day.format(DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM))) }
            }
            Text(stringResource(R.string.checkin_day), style = MaterialTheme.typography.headlineSmall)
            Text(stringResource(R.string.checkin_local, zone.id), style = MaterialTheme.typography.bodySmall)
            Row(horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                for (type in types) TextButton(onClick = { create = type.key; notice = 0 }) { Text(type.label) }
            }
            if (notice != 0 && create == null && ending == null) Text(stringResource(notice))
            LazyColumn(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                if (entries.isEmpty()) item { Text(stringResource(R.string.checkin_empty)) }
                items(entries, key = { it.id }) { entry ->
                    val schema = remember(entry.schemaJson, types) { entry.schemaJson?.let { Json.decodeFromString<FavoriteType>(it) }
                        ?: types.find { it.key == entry.type && it.version == entry.typeVersion } }
                    OutlinedCard(Modifier.fillMaxWidth()) {
                        Column(Modifier.padding(12.dp)) {
                            RecentEntry(entry, schema, onCorrect = { at, values ->
                                save { queue.correct(entry.id, entry.serverVersion, at, values) == 1 }
                            }, summary = {
                                CheckInSummary(entry, schema, zone)
                            })
                            if (schema?.fields?.any { it.key == "end" && it.kind == "time" } == true && entry.syncState != "rejected" &&
                                entry.correctionState !in listOf("pending", "conflict")) {
                                TextButton(onClick = { ending = entry.id; notice = 0 }) {
                                    Text(stringResource(if (entry.episodeUntilMs == null || entry.episodeUntilMs == OPEN_EPISODE)
                                        R.string.checkin_finish else R.string.checkin_change_end))
                                }
                            }
                        }
                    }
                }
            }
        }
        types.find { it.key == create }?.let { type ->
            CheckInForm(type, day, zone, busy, notice, { create = null }) { entry ->
                save { queue.insert(entry); true }
            }
        }
        entries.find { it.id == ending }?.let { entry ->
            val entryZone = ZoneId.of(entry.zone)
            val start = Instant.parse(entry.editedAt ?: entry.observedAt)
            val initial = rememberSaveable(entry.id) { entry.episodeUntilMs?.takeUnless { it == OPEN_EPISODE }
                ?: maxOf(System.currentTimeMillis(), start.toEpochMilli() + 60000) }
            AlertDialog(onDismissRequest = { if (!busy) ending = null }, title = { Text(stringResource(R.string.checkin_end)) },
                text = { Column(Modifier.verticalScroll(rememberScrollState())) {
                    val finish = JournalMoment(Instant.ofEpochMilli(initial).atZone(entryZone))?.let(Instant::parse)
                    if (finish != null && finish <= start) Text(stringResource(R.string.checkin_end_order))
                    if (notice != 0) Text(stringResource(notice))
                    Button(enabled = !busy && finish != null && finish > start, onClick = {
                        val values = JSONObject(entry.editedValues ?: entry.valuesJson).put("end", finish.toString())
                        save { queue.correct(entry.id, entry.serverVersion, start.toString(), values.toString()) == 1 }
                    }) { Text(stringResource(R.string.save_correction)) }
                    if (entry.episodeUntilMs != null && entry.episodeUntilMs != OPEN_EPISODE)
                        TextButton(enabled = !busy, onClick = {
                            val values = JSONObject(entry.editedValues ?: entry.valuesJson).apply { remove("end") }
                            save { queue.correct(entry.id, entry.serverVersion, start.toString(), values.toString()) == 1 }
                        }) { Text(stringResource(R.string.checkin_clear_end)) }
                } }, confirmButton = {}, dismissButton = { TextButton(enabled = !busy, onClick = { ending = null }) { Text(stringResource(R.string.cancel)) } })
        }
    }
}

@Composable
private fun CheckInSummary(entry: PendingEntry, type: FavoriteType?, zone: ZoneId) {
    val start = Instant.parse(entry.editedAt ?: entry.observedAt)
    val time = DateTimeFormatter.ofLocalizedDateTime(FormatStyle.SHORT).withZone(zone)
    val values = JSONObject(entry.editedValues ?: entry.valuesJson)
    val rating = if (entry.type == "headache") values.optString("severity") else stringResource(R.string.checkin_score, values.optInt("score"))
    Text(listOf(type?.label ?: entry.type, rating).joinToString(" · "), style = MaterialTheme.typography.titleMedium)
    val end = entry.episodeUntilMs
    Text(when (end) {
        null -> if (values.isNull("end")) time.format(start) else
            stringResource(R.string.checkin_legacy_end, time.format(start), values.optString("end"))
        OPEN_EPISODE -> stringResource(R.string.checkin_open, time.format(start))
        else -> stringResource(R.string.checkin_span, time.format(start), time.format(Instant.ofEpochMilli(end)),
            (end - start.toEpochMilli()) / 60000)
    })
}

@Composable
private fun CheckInForm(type: FavoriteType, day: LocalDate, zone: ZoneId, busy: Boolean, notice: Int,
    cancel: () -> Unit, save: (PendingEntry) -> Unit) {
    val seed = rememberSaveable { val now = Instant.ofEpochMilli(System.currentTimeMillis()).atZone(zone)
        now.with(day).toInstant().toEpochMilli() }
    val start = Instant.ofEpochMilli(seed).atZone(zone)
    var value by rememberSaveable { mutableStateOf("") }
    var editStart by rememberSaveable { mutableStateOf(day != LocalDate.now(zone)) }
    var setEnd by rememberSaveable { mutableStateOf(false) }
    val options = if (type.key == "headache") type.fields.single { it.key == "severity" }.options.orEmpty()
        else (1..5).map { it.toString() }
    AlertDialog(onDismissRequest = { if (!busy) cancel() }, title = { Text(type.label) },
        text = { Column(Modifier.verticalScroll(rememberScrollState())) {
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                for (option in options) FilterChip(selected = value == option, onClick = { value = option }, label = { Text(option) })
            }
            TextButton(onClick = { editStart = true }) { Text(stringResource(R.string.checkin_start)) }
            val at = if (editStart) JournalMoment(start)?.let(Instant::parse) else start.toInstant()
            if (type.fields.any { it.key == "end" && it.kind == "time" }) {
                FilterChip(selected = setEnd, onClick = { setEnd = !setEnd }, label = { Text(stringResource(R.string.checkin_known_end)) })
            }
            val end = if (setEnd) JournalMoment(start.plusMinutes(30))?.let(Instant::parse) else null
            val ordered = !setEnd || (at != null && end != null && end > at)
            if (setEnd && !ordered) Text(stringResource(R.string.checkin_end_order))
            if (notice != 0) Text(stringResource(notice))
            Button(enabled = !busy && value.isNotEmpty() && at != null && ordered, onClick = {
                save(newCheckIn(type, value, requireNotNull(at), end, zone))
            }) { Text(stringResource(R.string.checkin_save)) }
        } }, confirmButton = {}, dismissButton = { TextButton(enabled = !busy, onClick = cancel) { Text(stringResource(R.string.cancel)) } })
}
