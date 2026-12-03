package ink.roes.lifeline

import android.Manifest
import android.app.NotificationManager
import android.content.Intent
import android.content.SharedPreferences
import android.content.pm.PackageManager
import android.database.SQLException
import android.os.Build
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.KeyboardType
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

@Composable
internal fun RoutePanel() {
    val context = LocalContext.current
    val history = remember { JournalDatabase.open(context).routes() }
    val recent by remember { history.recent() }.collectAsState(initial = emptyList())
    val active = recent.firstOrNull { it.endedAt == null }
    val scope = rememberCoroutineScope()
    var expanded by rememberSaveable { mutableStateOf(false) }
    var configure by rememberSaveable { mutableStateOf(false) }
    var confirmErase by rememberSaveable { mutableStateOf(false) }
    var notice by remember { mutableIntStateOf(0) }
    LaunchedEffect(Unit) {
        try { withContext(Dispatchers.IO) { RouteService.recover(context) } }
        catch (_: SQLException) { notice = R.string.route_storage_error }
    }
    OutlinedButton(onClick = { expanded = !expanded }) {
        Text(stringResource(if (active != null) R.string.route_active else R.string.routes))
    }
    if (!expanded) return
    OutlinedButton(onClick = { context.startActivity(Intent(context, RouteMapActivity::class.java)) }) {
        Text(stringResource(R.string.route_map))
    }
    Text(stringResource(R.string.route_explanation))
    RouteSyncPanel(history)
    fun start() {
        notice = 0
        try { context.startForegroundService(Intent(context, RouteService::class.java).setAction(RouteService.START)) }
        catch (_: SecurityException) { notice = R.string.route_permission }
        catch (_: IllegalStateException) { notice = R.string.route_retry }
    }
    val permissions = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {
        if (RouteService.permitted(context)) start() else notice = R.string.route_permission
    }
    if (active == null) {
        Button(onClick = {
            val requested = mutableListOf<String>()
            if (!RouteService.permitted(context)) {
                requested.add(Manifest.permission.ACCESS_COARSE_LOCATION)
                requested.add(Manifest.permission.ACCESS_FINE_LOCATION)
            }
            if (Build.VERSION.SDK_INT >= 33 && context.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)
                != PackageManager.PERMISSION_GRANTED) requested.add(Manifest.permission.POST_NOTIFICATIONS)
            if (requested.isEmpty()) start() else permissions.launch(requested.toTypedArray())
        }) { Text(stringResource(R.string.route_start)) }
        TextButton(onClick = { configure = !configure }) { Text(stringResource(R.string.route_settings)) }
        if (configure) RouteSettingsEditor { configure = false }
    } else {
        Button(onClick = { context.startService(Intent(context, RouteService::class.java).setAction(RouteService.PAUSE)) }) {
            Text(stringResource(R.string.route_pause))
        }
        val manager = context.getSystemService(NotificationManager::class.java)
        if (!manager.areNotificationsEnabled() || manager.getNotificationChannel(RouteService.CHANNEL)?.importance == NotificationManager.IMPORTANCE_NONE)
            Text(stringResource(R.string.route_notifications_off))
    }
    if (notice != 0) Text(stringResource(notice))
    for (session in recent) key(session.id) { RouteDetails(session) }
    if (active == null && recent.isNotEmpty())
        TextButton(onClick = { confirmErase = true }) { Text(stringResource(R.string.route_erase)) }
    if (confirmErase) AlertDialog(onDismissRequest = { confirmErase = false },
        title = { Text(stringResource(R.string.route_erase)) }, text = { Text(stringResource(R.string.route_erase_detail)) },
        confirmButton = { TextButton(onClick = {
            scope.launch {
                try { history.eraseFinished() }
                catch (_: SQLException) { notice = R.string.route_storage_error }
            }
            confirmErase = false
        }) {
            Text(stringResource(R.string.route_erase_confirm)) } },
        dismissButton = { TextButton(onClick = { confirmErase = false }) { Text(stringResource(R.string.cancel)) } })
}

@Composable
private fun RouteSyncPanel(history: RouteHistory) {
    val context = LocalContext.current
    val phone = remember { PhoneConnection(context.applicationContext) }
    val prefs = phone.preferences
    var credential by remember { mutableStateOf(prefs.getString("credential", null)) }
    var enabled by remember { mutableStateOf(prefs.getBoolean(RouteUpload.ENABLED, false)) }
    var identityError by remember { mutableStateOf(prefs.getBoolean(RouteUpload.IDENTITY_ERROR, false)) }
    var confirm by rememberSaveable { mutableStateOf(false) }
    DisposableEffect(prefs) {
        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, _ ->
            credential = prefs.getString("credential", null)
            enabled = prefs.getBoolean(RouteUpload.ENABLED, false)
            identityError = prefs.getBoolean(RouteUpload.IDENTITY_ERROR, false)
        }
        prefs.registerOnSharedPreferenceChangeListener(listener)
        onDispose { prefs.unregisterOnSharedPreferenceChangeListener(listener) }
    }
    if (enabled) {
        if (credential != null) {
            val grant = remember(credential) { RouteUpload.receiptKey(requireNotNull(credential)) }
            val pending by remember(grant) { history.pendingCount(grant) }.collectAsState(initial = 0)
            val refused by remember(grant) { history.rejectedCount(grant) }.collectAsState(initial = 0)
            Text(stringResource(R.string.route_waiting, pending, refused))
            if (identityError) Text(stringResource(R.string.route_identity_error))
            TextButton(onClick = { RouteUpload.schedule(context) }) { Text(stringResource(R.string.sync_now)) }
        } else Text(stringResource(R.string.route_pair_first))
        OutlinedButton(onClick = { RouteUpload.setEnabled(context, false) }) { Text(stringResource(R.string.route_sync_disable)) }
    } else if (credential != null) {
        OutlinedButton(onClick = { confirm = true }) { Text(stringResource(R.string.route_sync_enable)) }
    } else Text(stringResource(R.string.route_pair_first))
    if (confirm && credential != null) AlertDialog(onDismissRequest = { confirm = false },
        title = { Text(stringResource(R.string.route_sync_enable)) },
        text = { Text(stringResource(R.string.route_sync_consent, phone.origin.orEmpty())) },
        confirmButton = { TextButton(onClick = { if (phone.isPaired) RouteUpload.setEnabled(context, true); confirm = false }) {
            Text(stringResource(R.string.route_sync_confirm)) } },
        dismissButton = { TextButton(onClick = { confirm = false }) { Text(stringResource(R.string.cancel)) } })
}

@Composable
private fun RouteDetails(session: RouteSession) {
    val formatter = remember(session.zone) { DateTimeFormatter.ofLocalizedDateTime(FormatStyle.SHORT).withZone(ZoneId.of(session.zone)) }
    fun format(time: Long) = formatter.format(Instant.ofEpochMilli(time))
    val status = when (session.endReason) {
        null -> R.string.route_active
        "paused" -> R.string.route_paused
        "permission" -> R.string.route_permission
        "unavailable" -> R.string.route_unavailable
        "reboot" -> R.string.route_reboot
        "storage" -> R.string.save_failed
        else -> R.string.route_interrupted
    }
    val times = listOfNotNull(format(session.startedAt), session.endedAt?.let(::format)).joinToString(" – ")
    Text(times + " · " + stringResource(status), style = MaterialTheme.typography.titleSmall)
    val lastActivity = session.lastReceived ?: session.startedAt
    val gapAfterMillis = (2 * session.intervalSeconds + 30) * 1000L
    val trailingGap = session.endedAt != null && session.endedAt - lastActivity > gapAfterMillis
    Text(stringResource(R.string.route_counts, session.pointCount, session.gapCount + if (trailingGap) 1 else 0))
    session.lastReceived?.let { Text(stringResource(R.string.route_last_fix, format(it))) }
    if (session.endedAt == null) {
        Text(stringResource(R.string.route_cadence, stringResource(profileLabel(RouteProfile.valueOf(session.profile))), session.intervalSeconds))
        val now by produceState(System.currentTimeMillis()) { while (true) { value = System.currentTimeMillis(); delay(15_000) } }
        if (now - lastActivity > gapAfterMillis)
            Text(stringResource(R.string.route_missing_fix))
    }
}

private fun profileLabel(profile: RouteProfile) = when (profile) {
    RouteProfile.MOVING -> R.string.route_moving
    RouteProfile.BALANCED -> R.string.route_balanced
    RouteProfile.STATIONARY -> R.string.route_stationary
    RouteProfile.SAVER -> R.string.route_saver
}

@Composable
private fun RouteSettingsEditor(onDone: () -> Unit) {
    val context = LocalContext.current
    val saved = remember { RouteSettings.load(context) }
    var fields by rememberSaveable {
        mutableStateOf(arrayOf(saved.moving, saved.balanced, saved.stationary, saved.saver, saved.lowBattery,
            saved.balancedBattery).map(Int::toString).toTypedArray())
    }
    val labels = RouteProfile.entries.map(::profileLabel) + listOf(R.string.route_low_threshold, R.string.route_balanced_threshold)
    Text(stringResource(R.string.route_settings_hint))
    labels.forEachIndexed { index, label ->
        OutlinedTextField(fields[index], { text -> fields = fields.copyOf().also { it[index] = text } },
            label = { Text(stringResource(label)) }, singleLine = true, keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number))
    }
    val numbers = fields.map { it.toIntOrNull() ?: -1 }
    val next = RouteSettings(numbers[0], numbers[1], numbers[2], numbers[3], numbers[4], numbers[5])
    if (!next.valid()) Text(stringResource(R.string.route_settings_invalid))
    Button(enabled = next.valid(), onClick = { next.save(context); onDone() }) { Text(stringResource(R.string.route_settings_save)) }
}
