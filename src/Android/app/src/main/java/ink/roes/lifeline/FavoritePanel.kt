package ink.roes.lifeline

import android.Manifest
import android.content.SharedPreferences
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.provider.Settings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONObject

@Composable
internal fun FavoritePanel(onRecord: (PendingEntry) -> Unit) {
    val context = LocalContext.current
    val store = remember { Favorites(context.applicationContext) }
    val scope = rememberCoroutineScope()
    var items by remember { mutableStateOf(store.list()) }
    var types by remember { mutableStateOf(store.types()) }
    var enabled by remember { mutableStateOf(store.enabled) }
    var manage by rememberSaveable { mutableStateOf(false) }
    var edit by rememberSaveable { mutableStateOf<String?>(null) }
    var notice by remember { mutableIntStateOf(0) }
    var loading by remember { mutableStateOf(false) }
    DisposableEffect(store) {
        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, _ ->
            items = store.list()
            types = store.types()
            enabled = store.enabled
        }
        store.preferences.registerOnSharedPreferenceChangeListener(listener)
        onDispose { store.preferences.unregisterOnSharedPreferenceChangeListener(listener) }
    }
    fun enable() {
        notice = if (store.enable()) 0 else R.string.notification_disabled
    }
    val permission = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { allowed ->
        if (allowed) enable() else notice = R.string.notification_disabled
    }
    fun fetchTypes() {
        scope.launch {
            loading = true
            notice = 0
            try { withContext(Dispatchers.IO) { store.refreshTypes() } }
            catch (e: CancellationException) { throw e }
            catch (_: Exception) { notice = R.string.types_unavailable }
            finally { loading = false }
        }
    }
    if (!manage) {
        items.forEach { favorite ->
            Button(onClick = { onRecord(favorite.entry()) }) { Text(favorite.name) }
        }
    }
    OutlinedButton(onClick = {
        manage = !manage
        edit = null
        if (manage && PhoneConnection(context).isPaired) fetchTypes()
    }) { Text(stringResource(if (manage) R.string.close_favorites else R.string.manage_favorites)) }
    if (manage) {
        Text(stringResource(R.string.lock_hint))
        val selected = items.find { it.id == edit }
        if (edit == "new" || selected != null) {
            key(edit) {
                FavoriteEditor(selected, types, items.count { it.pinned && it.id != edit }, onCancel = { edit = null },
                    onSave = { name, type, inputs, pin ->
                        store.replace(selected?.id, name, type, inputs, pin)
                        edit = null
                    }, onRemove = { selected?.let { store.remove(it.id) }; edit = null })
            }
        } else {
            for (favorite in items) {
                OutlinedButton(onClick = { edit = favorite.id }) {
                    Text(stringResource(if (favorite.pinned) R.string.edit_pinned else R.string.edit_favorite, favorite.name))
                }
            }
            Button(onClick = { edit = "new" }) { Text(stringResource(R.string.add_favorite)) }
            if (PhoneConnection(context).isPaired) {
                TextButton(enabled = !loading, onClick = { fetchTypes() }) { Text(stringResource(R.string.refresh_types)) }
            }
            if (enabled) {
                Text(stringResource(R.string.lock_instructions))
                OutlinedButton(onClick = { store.disable(); notice = 0 }) { Text(stringResource(R.string.disable_shortcut)) }
            } else {
                OutlinedButton(enabled = items.any { it.pinned }, onClick = {
                    if (Build.VERSION.SDK_INT >= 33 && context.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)
                        != PackageManager.PERMISSION_GRANTED) permission.launch(Manifest.permission.POST_NOTIFICATIONS)
                    else enable()
                }) { Text(stringResource(R.string.enable_shortcut)) }
            }
            if (enabled || notice == R.string.notification_disabled) {
                TextButton(onClick = {
                    context.startActivity(Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS)
                        .putExtra(Settings.EXTRA_APP_PACKAGE, context.packageName))
                }) { Text(stringResource(R.string.android_notification_settings)) }
            }
        }
        if (notice != 0) Text(stringResource(notice))
    }
}

@Composable
private fun FavoriteEditor(
    existing: Favorite?, types: List<FavoriteType>, otherPins: Int, onCancel: () -> Unit,
    onSave: (String, FavoriteType, Map<String, String>, Boolean) -> Unit, onRemove: () -> Unit
) {
    var typeKey by rememberSaveable { mutableStateOf(existing?.type?.key ?: types.first().key) }
    val type = existing?.type ?: types.find { it.key == typeKey } ?: types.first()
    var name by rememberSaveable { mutableStateOf(existing?.name ?: "") }
    var pinned by rememberSaveable { mutableStateOf(existing?.pinned ?: false) }
    val initial = remember(existing) {
        val json = JSONObject(existing?.valuesJson ?: "{}")
        HashMap(json.keys().asSequence().associateWith { json.get(it).toString() })
    }
    var inputs by rememberSaveable(type.key, type.version) { mutableStateOf(initial) }
    if (existing == null) {
        Picker(stringResource(R.string.entry_type), type.label, types.map { it.key to it.label }) { typeKey = it }
    } else Text(type.label)
    OutlinedTextField(name, { name = it }, singleLine = true, label = { Text(stringResource(R.string.favorite_name)) })
    JournalFields(type, inputs) { key, value -> inputs = HashMap(inputs).apply { put(key, value) } }
    Row(verticalAlignment = Alignment.CenterVertically) {
        Checkbox(checked = pinned, enabled = pinned || otherPins < 3, onCheckedChange = { pinned = it })
        Text(stringResource(R.string.pin_favorite))
    }
    Button(enabled = name.trim().length in 1..50 && type.values(inputs) != null,
        onClick = { onSave(name, type, inputs, pinned) }) { Text(stringResource(R.string.save_favorite)) }
    OutlinedButton(onClick = onCancel) { Text(stringResource(R.string.cancel)) }
    if (existing != null) TextButton(onClick = onRemove) { Text(stringResource(R.string.remove_favorite)) }
}

@Composable
internal fun JournalFields(type: FavoriteType, inputs: Map<String, String>, onChange: (String, String) -> Unit) {
    val blank = stringResource(R.string.no_value)
    for (field in type.fields.filter { it.repeatable }) {
        val value = inputs[field.key].orEmpty()
        val label = listOfNotNull(field.label, field.unit).joinToString(" · ") + if (field.required) " *" else ""
        val update: (String) -> Unit = { onChange(field.key, it) }
        when (field.kind) {
            "choice", "bool" -> {
                val options = if (field.kind == "choice") field.options.orEmpty().map { it to it }
                    else listOf("true" to stringResource(R.string.yes), "false" to stringResource(R.string.no))
                Picker(label, options.find { it.first == value }?.second ?: blank,
                    if (field.required) options else listOf("" to blank) + options, update)
            }
            else -> {
                val range = listOfNotNull(field.min?.toString(), field.max?.toString()).joinToString(" – ")
                OutlinedTextField(value, update, singleLine = field.kind != "text", label = { Text(label) },
                    supportingText = if (range.isEmpty()) null else { { Text(range) } })
            }
        }
    }
}

@Composable
private fun Picker(label: String, current: String, options: List<Pair<String, String>>, select: (String) -> Unit) {
    var expanded by remember { mutableStateOf(false) }
    Box {
        OutlinedButton(onClick = { expanded = true }) { Text("$label · $current") }
        DropdownMenu(expanded = expanded, onDismissRequest = { expanded = false }) {
            for ((value, text) in options) DropdownMenuItem(text = { Text(text) }, onClick = { select(value); expanded = false })
        }
    }
}
