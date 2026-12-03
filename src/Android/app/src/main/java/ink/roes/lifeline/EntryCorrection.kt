package ink.roes.lifeline

import android.app.DatePickerDialog
import android.app.TimePickerDialog
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import java.time.Instant
import java.time.LocalDate
import java.time.LocalTime
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import org.json.JSONObject

@Composable
internal fun RecentEntry(entry: PendingEntry, type: FavoriteType?, summary: (@Composable () -> Unit)? = null,
    onCorrect: (String, String) -> Unit) {
    val observed = entry.editedAt ?: entry.observedAt
    val local = Instant.parse(observed).atZone(ZoneId.of(entry.zone))
    val values = remember(entry) { JSONObject(entry.editedValues ?: entry.valuesJson) }
    val detail = values.keys().asSequence().joinToString(" · ") { key ->
        val field = type?.fields?.find { it.key == key }
        listOfNotNull(field?.label ?: key, values.get(key).toString(), field?.unit).joinToString(" ")
    }
    val state = when {
        entry.syncState == "rejected" -> R.string.entry_rejected
        entry.correctionState == "pending" -> R.string.correction_pending
        entry.correctionState == "conflict" -> R.string.correction_conflict
        entry.correctionState == "invalid" -> R.string.correction_invalid
        entry.syncState == "sent" -> R.string.entry_sent
        else -> R.string.entry_pending
    }
    if (summary == null) Text(listOf(DateTimeFormatter.ofLocalizedDateTime(FormatStyle.SHORT).format(local), type?.label ?: entry.type,
        detail, stringResource(state)).filter { it.isNotBlank() }.joinToString(" · "))
    else { summary(); Text(stringResource(state), style = MaterialTheme.typography.bodySmall) }
    if (entry.syncState == "rejected" || entry.correctionState in listOf("pending", "conflict")) return
    if (type == null) {
        Text(stringResource(R.string.correction_unknown_schema))
        return
    }
    var editing by rememberSaveable(entry.serverVersion) { mutableStateOf(false) }
    if (!editing) {
        TextButton(onClick = { editing = true }) { Text(stringResource(R.string.edit_entry)) }
        return
    }
    var inputs by rememberSaveable { mutableStateOf(HashMap(values.keys().asSequence().associateWith { values.get(it).toString() })) }
    JournalFields(type, inputs) { key, value -> inputs = HashMap(inputs).apply { put(key, value) } }
    val instant = JournalMoment(local)
    val updated = type.values(inputs)?.apply {
        for (field in type.fields.filterNot { it.repeatable }) if (values.has(field.key)) put(field.key, values.get(field.key))
    }
    val endFits = entry.episodeUntilMs?.let { end -> instant != null && Instant.parse(instant).toEpochMilli() < end } ?: true
    if (instant != null && !endFits) Text(stringResource(R.string.checkin_end_order))
    Button(enabled = updated != null && instant != null && endFits, onClick = {
        onCorrect(requireNotNull(instant), requireNotNull(updated).toString())
        editing = false
    }) { Text(stringResource(R.string.save_correction)) }
    OutlinedButton(onClick = { editing = false }) { Text(stringResource(R.string.cancel)) }
}

@Composable
internal fun JournalMoment(local: java.time.ZonedDateTime): String? {
    val context = LocalContext.current
    var day by rememberSaveable { mutableStateOf(local.toLocalDate().toEpochDay()) }
    var minute by rememberSaveable { mutableIntStateOf(local.hour * 60 + local.minute) }
    val date = LocalDate.ofEpochDay(day)
    val time = LocalTime.of(minute / 60, minute % 60)
    OutlinedButton(onClick = {
        DatePickerDialog(context, { _, year, month, d -> day = LocalDate.of(year, month + 1, d).toEpochDay() },
            date.year, date.monthValue - 1, date.dayOfMonth).show()
    }) { Text(DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM).format(date)) }
    OutlinedButton(onClick = {
        TimePickerDialog(context, { _, hour, m -> minute = hour * 60 + m }, time.hour, time.minute, true).show()
    }) { Text(DateTimeFormatter.ofLocalizedTime(FormatStyle.SHORT).format(time) + " · " + local.zone.id) }
    val localTime = date.atTime(time)
    val offsets = local.zone.rules.getValidOffsets(localTime)
    var offset by rememberSaveable(day, minute) {
        mutableStateOf(if (localTime == local.toLocalDateTime().withSecond(0).withNano(0)) local.offset.id
            else offsets.singleOrNull()?.id)
    }
    if (offsets.isEmpty()) Text(stringResource(R.string.correction_time_gap))
    if (offsets.size > 1) {
        Text(stringResource(R.string.correction_time_overlap))
        for (choice in offsets) FilterChip(selected = offset == choice.id, onClick = { offset = choice.id },
            label = { Text("UTC" + choice.id) })
    }
    val selected = offsets.find { it.id == offset }
    return if (localTime == local.toLocalDateTime().withSecond(0).withNano(0) && selected == local.offset)
        local.toInstant().toString() else selected?.let { localTime.toInstant(it).toString() }
}
