package ink.roes.lifeline

import android.app.DatePickerDialog
import android.app.TimePickerDialog
import androidx.compose.foundation.layout.*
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
import java.time.LocalTime
import java.time.ZoneId
import java.time.ZonedDateTime
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import org.json.JSONObject
import org.json.JSONArray

@Composable
internal fun RecentEntry(
    entry: PendingEntry,
    type: FavoriteType?,
    summary: (@Composable () -> Unit)? = null,
    extraActions: (@Composable RowScope.() -> Unit)? = null,
    onDelete: (() -> Unit)? = null,
    onCorrect: (String, String) -> Unit,
) {
    val observed = entry.editedAt ?: entry.observedAt
    val local = Instant.parse(observed).atZone(ZoneId.of(entry.zone))
    val values = remember(entry) { JSONObject(entry.editedValues ?: entry.valuesJson) }
    val detail = remember(entry, type) {
        values.keys().asSequence().mapNotNull { key ->
            if (key == "end") return@mapNotNull null
            val field = type?.fields?.find { it.key == key }
            val raw = values.get(key)
            val rendered = when {
                raw is Number && raw.toDouble() % 1.0 == 0.0 -> raw.toLong().toString()
                field?.kind == "ingredients" && raw is JSONArray ->
                    (0 until raw.length()).mapNotNull { raw.optJSONObject(it)?.optString("name") }.joinToString(", ")
                else -> raw.toString()
            }
            if (rendered.isBlank()) return@mapNotNull null
            listOfNotNull(field?.label ?: key, rendered, field?.unit).joinToString(" ")
        }.joinToString(" · ")
    }
    val (stateLabel, stateTone) = when {
        entry.syncState == "rejected" -> R.string.entry_rejected to StatusTone.Danger
        entry.correctionState == "delete_pending" -> R.string.delete_pending to StatusTone.Warning
        entry.correctionState == "delete_conflict" -> R.string.delete_conflict to StatusTone.Danger
        entry.correctionState == "pending" -> R.string.correction_pending to StatusTone.Warning
        entry.correctionState == "conflict" -> R.string.correction_conflict to StatusTone.Danger
        entry.correctionState == "invalid" -> R.string.correction_invalid to StatusTone.Danger
        entry.syncState == "sent" -> R.string.entry_sent to StatusTone.Positive
        else -> R.string.entry_pending to StatusTone.Warning
    }
    val canEdit = entry.syncState != "rejected" &&
        entry.correctionState !in listOf("pending", "conflict", "delete_pending", "delete_conflict")
    val canDelete = onDelete != null &&
        entry.correctionState !in listOf("pending", "delete_pending")
    var editing by rememberSaveable(entry.id, entry.serverVersion) { mutableStateOf(false) }
    var confirmDelete by rememberSaveable(entry.id, entry.serverVersion) { mutableStateOf(false) }

    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            verticalAlignment = Alignment.Top,
            horizontalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            TintedIconBadge(
                iconRes = iconForEntryType(entry.type),
                size = 38.dp,
                iconSize = 19.dp,
            )
            Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(3.dp)) {
                if (summary != null) {
                    summary()
                } else {
                    Text(
                        type?.label ?: entry.type,
                        style = MaterialTheme.typography.titleMedium,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                    if (detail.isNotBlank()) {
                        Text(
                            detail,
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                    Text(
                        DateTimeFormatter.ofLocalizedDateTime(FormatStyle.SHORT).format(local),
                        style = MaterialTheme.typography.labelSmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
            }
            if (stateTone != StatusTone.Danger || stateLabel == R.string.entry_rejected) {
                StatusBadge(text = stringResource(stateLabel), tone = stateTone)
            }
        }

        if (stateLabel in listOf(R.string.correction_conflict, R.string.correction_invalid, R.string.delete_conflict)) {
            val (bg, fg) = statusColors(StatusTone.Danger)
            Surface(color = bg, shape = MaterialTheme.shapes.small, modifier = Modifier.fillMaxWidth()) {
                Text(
                    stringResource(stateLabel),
                    style = MaterialTheme.typography.bodySmall,
                    color = fg,
                    modifier = Modifier.padding(10.dp),
                )
            }
        }

        if (canEdit && type == null) {
            Text(
                stringResource(R.string.correction_unknown_schema),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }

        val showDirectDelete = canDelete && (!canEdit || type == null)
        if ((canEdit && type != null) || showDirectDelete || extraActions != null) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(8.dp, Alignment.End),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                extraActions?.invoke(this)
                if (showDirectDelete) {
                    TextButton(
                        onClick = { confirmDelete = true },
                        colors = ButtonDefaults.textButtonColors(contentColor = MaterialTheme.colorScheme.error),
                        contentPadding = PaddingValues(horizontal = 10.dp, vertical = 4.dp),
                    ) {
                        Icon(painterResource(R.drawable.ic_delete), contentDescription = null, modifier = Modifier.size(15.dp))
                        Spacer(Modifier.width(5.dp))
                        Text(stringResource(R.string.delete_short))
                    }
                }
                if (canEdit && type != null) {
                    TextButton(
                        onClick = { editing = true },
                        contentPadding = PaddingValues(horizontal = 10.dp, vertical = 4.dp),
                    ) {
                        Icon(painterResource(R.drawable.ic_edit), contentDescription = null, modifier = Modifier.size(15.dp))
                        Spacer(Modifier.width(5.dp))
                        Text(stringResource(R.string.edit_short))
                    }
                }
            }
        }
    }

    if (editing && type != null) {
        var inputs by rememberSaveable(entry.id, entry.serverVersion) {
            mutableStateOf(HashMap(values.keys().asSequence().associateWith { values.get(it).toString() }))
        }
        var currentInstant by rememberSaveable(entry.id, entry.serverVersion) { mutableStateOf(local.toInstant().toString()) }
        val event = Instant.parse(currentInstant).atZone(local.zone)
        val updated = type.manualValues(inputs, event, values)
        val timeError = updated?.let { type.timeError(it, event) }

        AlertDialog(
            onDismissRequest = { editing = false },
            title = { Text(stringResource(R.string.edit_entry)) },
            text = {
                Column(
                    modifier = Modifier.fillMaxWidth().verticalScroll(rememberScrollState()),
                    verticalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    if (type.isDayConfirmation) {
                        JournalDateField(stringResource(R.string.journal_confirm_day), event.toLocalDate(), event.toLocalDate()) {
                            if (it != null && it <= LocalDate.now(event.zone)) {
                                currentInstant = it.atTime(23, 59).atZone(event.zone).toInstant().toString()
                            }
                        }
                        Text(event.zone.id, style = MaterialTheme.typography.labelSmall)
                    } else {
                        JournalTimeField(stringResource(R.string.journal_occurred_at), event, local, false) {
                            if (it != null) currentInstant = it.toInstant().toString()
                        }
                    }
                    ManualJournalFields(type, inputs, event) { key, value ->
                        inputs = HashMap(inputs).apply { put(key, value) }
                    }
                    if (timeError != null) {
                        Text(
                            stringResource(timeError),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.error,
                        )
                    }
                    if (canDelete) {
                        HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                        TextButton(
                            onClick = {
                                editing = false
                                confirmDelete = true
                            },
                            colors = ButtonDefaults.textButtonColors(contentColor = MaterialTheme.colorScheme.error),
                            contentPadding = PaddingValues(horizontal = 4.dp, vertical = 4.dp),
                        ) {
                            Icon(painterResource(R.drawable.ic_delete), contentDescription = null, modifier = Modifier.size(16.dp))
                            Spacer(Modifier.width(6.dp))
                            Text(stringResource(R.string.delete_entry))
                        }
                    }
                }
            },
            confirmButton = {
                Button(
                    enabled = updated != null && timeError == null,
                    onClick = {
                        onCorrect(currentInstant, requireNotNull(updated).toString())
                        editing = false
                    },
                ) {
                    Text(stringResource(R.string.save_correction))
                }
            },
            dismissButton = {
                TextButton(onClick = { editing = false }) {
                    Text(stringResource(R.string.cancel))
                }
            },
        )
    }

    if (confirmDelete && onDelete != null) {
        AlertDialog(
            onDismissRequest = { confirmDelete = false },
            title = { Text(stringResource(R.string.delete_entry)) },
            text = {
                Text(
                    stringResource(
                        if (entry.syncState == "sent") R.string.delete_confirm_synced
                        else R.string.delete_confirm_local
                    )
                )
            },
            confirmButton = {
                Button(
                    onClick = {
                        confirmDelete = false
                        onDelete()
                    },
                    colors = ButtonDefaults.buttonColors(containerColor = MaterialTheme.colorScheme.error),
                ) {
                    Text(stringResource(R.string.delete_short))
                }
            },
            dismissButton = {
                TextButton(onClick = { confirmDelete = false }) {
                    Text(stringResource(R.string.cancel))
                }
            },
        )
    }
}

@Composable
internal fun JournalMoment(local: ZonedDateTime): String? {
    val context = LocalContext.current
    var day by rememberSaveable { mutableStateOf(local.toLocalDate().toEpochDay()) }
    var minute by rememberSaveable { mutableIntStateOf(local.hour * 60 + local.minute) }
    val date = LocalDate.ofEpochDay(day)
    val time = LocalTime.of(minute / 60, minute % 60)
    var resolved: String? = null

    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            OutlinedButton(
                onClick = {
                    DatePickerDialog(
                        context,
                        { _, year, month, d -> day = LocalDate.of(year, month + 1, d).toEpochDay() },
                        date.year,
                        date.monthValue - 1,
                        date.dayOfMonth,
                    ).show()
                },
                modifier = Modifier.weight(1f),
                shape = MaterialTheme.shapes.small,
                contentPadding = PaddingValues(horizontal = 10.dp, vertical = 10.dp),
            ) {
                Icon(painterResource(R.drawable.ic_calendar), contentDescription = null, modifier = Modifier.size(16.dp))
                Spacer(Modifier.width(6.dp))
                Text(
                    DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM).format(date),
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
            OutlinedButton(
                onClick = {
                    TimePickerDialog(
                        context,
                        { _, hour, m -> minute = hour * 60 + m },
                        time.hour,
                        time.minute,
                        true,
                    ).show()
                },
                modifier = Modifier.weight(1f),
                shape = MaterialTheme.shapes.small,
                contentPadding = PaddingValues(horizontal = 10.dp, vertical = 10.dp),
            ) {
                Icon(painterResource(R.drawable.ic_clock), contentDescription = null, modifier = Modifier.size(16.dp))
                Spacer(Modifier.width(6.dp))
                Text(
                    DateTimeFormatter.ofLocalizedTime(FormatStyle.SHORT).format(time),
                    maxLines = 1,
                )
            }
        }
        Text(
            local.zone.id,
            style = MaterialTheme.typography.labelSmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
        val localTime = date.atTime(time)
        val offsets = local.zone.rules.getValidOffsets(localTime)
        var offset by rememberSaveable(day, minute) {
            mutableStateOf(
                if (localTime == local.toLocalDateTime().withSecond(0).withNano(0)) local.offset.id
                else offsets.singleOrNull()?.id
            )
        }
        if (offsets.isEmpty()) {
            Text(
                stringResource(R.string.correction_time_gap),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.error,
            )
        }
        if (offsets.size > 1) {
            Text(stringResource(R.string.correction_time_overlap), style = MaterialTheme.typography.bodySmall)
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                for (choice in offsets) {
                    FilterChip(
                        selected = offset == choice.id,
                        onClick = { offset = choice.id },
                        label = { Text("UTC" + choice.id) },
                    )
                }
            }
        }
        val selected = offsets.find { it.id == offset }
        resolved = if (localTime == local.toLocalDateTime().withSecond(0).withNano(0) && selected == local.offset)
            local.toInstant().toString() else selected?.let { localTime.toInstant(it).toString() }
    }
    return resolved
}
