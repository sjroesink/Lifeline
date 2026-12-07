package ink.roes.lifeline

import android.app.DatePickerDialog
import android.database.SQLException
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import java.time.Instant
import java.time.LocalDate
import java.time.OffsetDateTime
import java.time.ZoneId
import java.time.ZonedDateTime
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import java.util.UUID
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.serialization.json.Json
import org.json.JSONArray
import org.json.JSONObject

internal fun FavoriteType.manualValues(
    inputs: Map<String, String>,
    observed: ZonedDateTime,
    previous: JSONObject? = null,
): JSONObject? {
    val structured = mutableMapOf<String, Any>()
    for (field in fields.filterNot { it.repeatable }) {
        val raw = inputs[field.key].orEmpty()
        val original = previous?.opt(field.key)?.takeUnless { it == JSONObject.NULL }
        when {
            isDayConfirmation && field.key == "day" -> structured[field.key] = observed.toLocalDate().toString()
            original != null && (raw == original.toString() || !field.manuallyEditable) -> structured[field.key] = original
            raw.isBlank() -> Unit
            field.kind == "ingredients" -> {
                val ingredients = packIngredients(raw) ?: return null
                if (ingredients.length() > 0) structured[field.key] = ingredients
            }
            field.kind == "date" -> {
                val date = runCatching { LocalDate.parse(raw) }.getOrNull() ?: return null
                if (date.year !in 1..9999) return null
                structured[field.key] = raw
            }
            field.kind == "time" -> {
                if (runCatching { OffsetDateTime.parse(raw) }.isFailure) return null
                structured[field.key] = raw
            }
        }
    }
    return values(inputs, structured)
}

internal fun FavoriteType.timeError(values: JSONObject, observed: ZonedDateTime): Int? {
    if (key in listOf("energy", "mood", "headache", "symptom")) {
        val end = episodeUntil(values, observed.zone.id, trackOpen = false)
        if (end != null && end <= observed.toInstant().toEpochMilli()) return R.string.checkin_end_order
    }
    if (key in listOf("journal.illness", "journal.vacation")) {
        val lastDay = values.optString("last_day").takeIf(String::isNotBlank)?.let(LocalDate::parse)
        if (lastDay != null && lastDay < observed.toLocalDate()) return R.string.journal_last_day_order
    }
    return null
}

private fun packIngredients(raw: String): JSONArray? {
    val ingredients = JSONArray(raw)
    if (ingredients.length() > 100) return null
    val packed = JSONArray()
    for (index in 0 until ingredients.length()) {
        val row = ingredients.getJSONObject(index)
        val name = row.optString("name")
        val weight = row.optString("grams")
        if (name.isBlank() || name.length > 150) return null
        val result = JSONObject(row.toString()).put("name", name)
        if (weight.isBlank()) {
            result.remove("grams")
            result.remove("portionOrigin")
        } else {
            val amount = weight.trim().replace(',', '.').toDoubleOrNull() ?: return null
            if (!amount.isFinite() || amount <= 0 || amount > 10000) return null
            result.put("grams", amount)
                .put("portionOrigin", row.optString("portionOrigin", "reported"))
        }
        packed.put(result)
    }
    return packed
}

@Composable
internal fun ManualJournalDialog(queue: JournalQueue, onDismiss: () -> Unit, onSaved: () -> Unit) {
    val context = LocalContext.current
    val store = remember(context) { Favorites(context.applicationContext) }
    var types by remember(store) { mutableStateOf(store.manualTypes()) }
    var zone by remember(store) { mutableStateOf(store.installationZone()) }
    val phoneZone = rememberSaveable { ZoneId.systemDefault().id }
    val openedAt = rememberSaveable { Instant.now().toString() }
    val id = rememberSaveable { UUID.randomUUID().toString() }
    var selectedSchema by rememberSaveable { mutableStateOf<String?>(null) }
    var selectedZone by rememberSaveable { mutableStateOf<String?>(null) }
    val type = remember(selectedSchema) { selectedSchema?.let { Json.decodeFromString<FavoriteType>(it) } }
    val scope = rememberCoroutineScope()
    var saving by remember { mutableStateOf(false) }
    var failed by remember { mutableStateOf(false) }
    var unavailable by remember { mutableStateOf(false) }

    LaunchedEffect(store) {
        if (!PhoneConnection(context).isPaired) return@LaunchedEffect
        try {
            withContext(Dispatchers.IO) { store.refreshTypes() }
            types = store.manualTypes()
            zone = store.installationZone()
        } catch (_: java.io.IOException) {
            unavailable = true
        } catch (_: IllegalArgumentException) {
            unavailable = true
        } catch (_: IllegalStateException) {
            unavailable = true
        }
    }

    key(type?.key, type?.version) {
        var inputs by rememberSaveable { mutableStateOf(HashMap(type?.defaultInputs(manual = true).orEmpty())) }
        val eventZone = if (type?.isDayConfirmation == true) selectedZone?.let(ZoneId::of) else ZoneId.of(phoneZone)
        val start = eventZone?.let { Instant.parse(openedAt).atZone(it) }
        var observedAt by rememberSaveable { mutableStateOf(openedAt) }
        var day by rememberSaveable(start?.zone?.id) { mutableStateOf(start?.toLocalDate()?.toString()) }
        val observed = if (type?.isDayConfirmation == true) {
            if (start == null || day == null) null else LocalDate.parse(day).atTime(23, 59).atZone(start.zone)
        } else start?.let { Instant.parse(observedAt).atZone(it.zone) }
        val values = observed?.let { type?.manualValues(inputs, it) }
        val timeError = if (values != null) type?.timeError(values, observed) else null

        AlertDialog(
            onDismissRequest = { if (!saving) onDismiss() },
            title = { Text(stringResource(R.string.journal_new_entry)) },
            text = {
                Column(
                    modifier = Modifier.fillMaxWidth().verticalScroll(rememberScrollState()),
                    verticalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    ChoiceDropdown(
                        label = stringResource(R.string.journal_entry_type),
                        current = type?.label ?: stringResource(R.string.journal_select_type),
                        options = types.filter { !it.isDayConfirmation || zone != null }.map { it.key to it.label },
                        onSelect = { key ->
                            val next = types.firstOrNull { it.key == key }
                            if (next != null && next != type && !saving) {
                                selectedZone = zone?.id
                                selectedSchema = Json.encodeToString(next)
                            }
                        },
                    )
                    if (type != null && observed != null) {
                        if (type.isDayConfirmation) {
                            JournalDateField(stringResource(R.string.journal_confirm_day), observed.toLocalDate(),
                                observed.toLocalDate()) { chosen ->
                                if (chosen != null && chosen <= LocalDate.now(observed.zone)) day = chosen.toString()
                            }
                            Text(observed.zone.id, style = MaterialTheme.typography.labelSmall)
                        } else {
                            JournalTimeField(stringResource(R.string.journal_occurred_at), observed, observed, false) {
                                if (it != null) observedAt = it.toInstant().toString()
                            }
                        }
                        ManualJournalFields(type, inputs, observed) { key, value ->
                            inputs = HashMap(inputs).apply { put(key, value) }
                        }
                    }
                    if (unavailable) Text(
                        stringResource(R.string.journal_cached_types), style = MaterialTheme.typography.bodySmall,
                    )
                    val notice = if (failed) R.string.save_failed else timeError
                    if (notice != null) Text(stringResource(notice), color = MaterialTheme.colorScheme.error)
                }
            },
            confirmButton = {
                Button(
                    enabled = values != null && timeError == null && !saving,
                    onClick = {
                        val schema = requireNotNull(type)
                        val event = requireNotNull(observed)
                        val captured = requireNotNull(values)
                        val until = if (schema.key in listOf("energy", "mood", "headache")) {
                            episodeUntil(captured, event.zone.id, schema.key == "headache")
                        } else null
                        val entry = PendingEntry.create(schema.key, schema.version, captured.toString()).copy(
                            id = id, observedAt = event.toInstant().toString(), zone = event.zone.id,
                            schemaJson = selectedSchema, episodeUntilMs = until,
                        )
                        saving = true
                        failed = false
                        scope.launch {
                            try {
                                // Keep the draft identity across recreation if Room commits before the UI resumes.
                                queue.insertOnce(entry)
                                JournalUpload.schedule(context)
                                onSaved()
                            } catch (e: CancellationException) {
                                throw e
                            } catch (_: SQLException) {
                                failed = true
                            } finally {
                                saving = false
                            }
                        }
                    },
                ) { Text(stringResource(R.string.journal_save)) }
            },
            dismissButton = { TextButton(enabled = !saving, onClick = onDismiss) { Text(stringResource(R.string.cancel)) } },
        )
    }
}

@Composable
internal fun ManualJournalFields(
    type: FavoriteType,
    inputs: Map<String, String>,
    observed: ZonedDateTime,
    onChange: (String, String) -> Unit,
) {
    JournalFields(type, inputs, onChange)
    for (field in type.fields) {
        if (!field.manuallyEditable || field.repeatable || type.isDayConfirmation && field.key == "day") continue
        key(field.key) {
            val raw = inputs[field.key].orEmpty()
            val label = field.label + if (field.required) " *" else ""
            when (field.kind) {
                "date" -> JournalDateField(label, raw.takeIf(String::isNotBlank)?.let(LocalDate::parse),
                    observed.toLocalDate(), !field.required) { onChange(field.key, it?.toString().orEmpty()) }
                "time" -> {
                    val local = runCatching { OffsetDateTime.parse(raw).atZoneSameInstant(observed.zone) }.getOrNull()
                    JournalTimeField(label, local, observed, !field.required, legacy = raw.takeIf { local == null }) {
                        onChange(field.key, it?.toInstant()?.toString().orEmpty())
                    }
                }
                "ingredients" -> IngredientFields(label, raw) { onChange(field.key, it) }
            }
        }
    }
}

@Composable
internal fun JournalDateField(
    label: String,
    value: LocalDate?,
    fallback: LocalDate,
    clearable: Boolean = false,
    onChange: (LocalDate?) -> Unit,
) {
    val context = LocalContext.current
    JournalPickerRow(label, value?.format(DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM)),
        onClear = if (clearable && value != null) ({ onChange(null) }) else null) {
        val initial = value ?: fallback
        DatePickerDialog(context, { _, year, month, day -> onChange(LocalDate.of(year, month + 1, day)) },
            initial.year, initial.monthValue - 1, initial.dayOfMonth).show()
    }
}

@Composable
internal fun JournalTimeField(
    label: String,
    value: ZonedDateTime?,
    fallback: ZonedDateTime,
    clearable: Boolean,
    legacy: String? = null,
    onChange: (ZonedDateTime?) -> Unit,
) {
    var editing by rememberSaveable { mutableStateOf(false) }
    val displayed = value?.format(DateTimeFormatter.ofLocalizedDateTime(FormatStyle.SHORT))
        ?: legacy?.takeIf(String::isNotBlank)
    JournalPickerRow(label, displayed,
        onClear = if (clearable && displayed != null) ({ onChange(null) }) else null) { editing = true }
    if (editing) {
        val initial = value ?: fallback
        var picked by remember { mutableStateOf<String?>(initial.toInstant().toString()) }
        AlertDialog(
            onDismissRequest = { editing = false },
            title = { Text(label) },
            text = {
                val resolved = JournalMoment(initial)
                SideEffect { picked = resolved }
            },
            confirmButton = {
                Button(enabled = picked != null, onClick = {
                    onChange(Instant.parse(requireNotNull(picked)).atZone(initial.zone))
                    editing = false
                }) { Text(stringResource(R.string.journal_use_time)) }
            },
            dismissButton = { TextButton(onClick = { editing = false }) { Text(stringResource(R.string.cancel)) } },
        )
    }
}

@Composable
private fun JournalPickerRow(label: String, displayed: String?, onClear: (() -> Unit)?, onPick: () -> Unit) {
    Row(horizontalArrangement = Arrangement.spacedBy(4.dp)) {
        OutlinedButton(onClick = onPick, modifier = Modifier.weight(1f), shape = MaterialTheme.shapes.small) {
            Column(modifier = Modifier.fillMaxWidth()) {
                Text(label, style = MaterialTheme.typography.labelSmall)
                Text(displayed ?: stringResource(R.string.no_value), style = MaterialTheme.typography.bodyMedium)
            }
        }
        if (onClear != null) TextButton(onClick = onClear) { Text(stringResource(R.string.journal_clear)) }
    }
}

@Composable
private fun IngredientFields(label: String, raw: String, onChange: (String) -> Unit) {
    val rows = remember(raw) {
        val array = JSONArray(raw.ifBlank { "[]" })
        List(array.length()) { index -> array.getJSONObject(index) }
    }
    fun update(index: Int, key: String, value: String) {
        val row = JSONObject(rows[index].toString()).put(key, value)
        if (key != "portionOrigin") row.remove("portionReference")
        if (key == "name") {
            for (name in listOf("kcal", "protein", "fat", "carbs", "reference", "nutritionOrigin")) row.remove(name)
        }
        if (key == "portionOrigin" && value != "estimated") row.remove("portionReference")
        onChange(JSONArray(rows.toMutableList().apply { set(index, row) }).toString())
    }
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Text(label, style = MaterialTheme.typography.labelLarge)
        for ((index, row) in rows.withIndex()) {
            val weight = row.optString("grams")
            OutlinedTextField(
                value = row.optString("name"), onValueChange = { update(index, "name", it) },
                label = { Text(stringResource(R.string.journal_ingredient_name)) },
                modifier = Modifier.fillMaxWidth(), singleLine = true,
            )
            OutlinedTextField(
                value = weight, onValueChange = { update(index, "grams", it) },
                label = { Text(stringResource(R.string.journal_ingredient_grams)) },
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal),
                modifier = Modifier.fillMaxWidth(), singleLine = true,
            )
            if (weight.isNotBlank()) {
                val origins = listOf(
                    "reported" to stringResource(R.string.journal_portion_reported),
                    "measured" to stringResource(R.string.journal_portion_measured),
                    "estimated" to stringResource(R.string.journal_portion_estimated),
                )
                ChoiceDropdown(
                    label = stringResource(R.string.journal_portion_origin),
                    current = origins.firstOrNull { it.first == row.optString("portionOrigin") }?.second
                        ?: origins.first().second,
                    options = origins, onSelect = { update(index, "portionOrigin", it) },
                )
            }
            TextButton(onClick = { onChange(JSONArray(rows.filterIndexed { i, _ -> i != index }).toString()) }) {
                Text(stringResource(R.string.journal_remove_ingredient))
            }
            HorizontalDivider()
        }
        TextButton(enabled = rows.size < 100, onClick = { onChange(JSONArray(rows + JSONObject()).toString()) }) {
            Text(stringResource(R.string.journal_add_ingredient))
        }
    }
}
