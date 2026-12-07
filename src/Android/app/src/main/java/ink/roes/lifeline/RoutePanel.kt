package ink.roes.lifeline

import android.Manifest
import android.app.NotificationManager
import android.content.Intent
import android.content.SharedPreferences
import android.content.pm.PackageManager
import android.database.SQLException
import android.net.Uri
import android.os.Build
import android.provider.Settings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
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
    val automatic by rememberRouteAutomationEnabled()
    val automationStatus by RouteAutomation.status.collectAsState()
    val waiting = automatic && automationStatus == RouteAutomationStatus.WaitingForLocation
    val recordingLabel = when {
        waiting -> R.string.route_automation_waiting
        active != null -> R.string.route_active
        else -> R.string.route_status_idle
    }
    val scope = rememberCoroutineScope()
    var configure by rememberSaveable { mutableStateOf(false) }
    var confirmErase by rememberSaveable { mutableStateOf(false) }
    var reviewWeek by rememberSaveable { mutableStateOf(false) }
    var notice by remember { mutableIntStateOf(0) }

    LaunchedEffect(Unit) {
        try {
            withContext(Dispatchers.IO) { RouteService.recover(context) }
        } catch (_: SQLException) {
            notice = R.string.route_storage_error
        }
    }

    fun start() {
        notice = 0
        try {
            context.startForegroundService(Intent(context, RouteService::class.java).setAction(RouteService.START))
        } catch (_: SecurityException) {
            notice = R.string.route_permission
        } catch (_: IllegalStateException) {
            notice = R.string.route_retry
        }
    }

    val permissions = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {
        if (RouteService.permitted(context)) start() else notice = R.string.route_permission
    }

    Column(verticalArrangement = Arrangement.spacedBy(14.dp)) {
        // Hero recording card
        LifelineCard(
            modifier = Modifier.fillMaxWidth(),
            borderColor = if (active != null) MaterialTheme.colorScheme.primary.copy(alpha = 0.45f)
                else MaterialTheme.colorScheme.outlineVariant,
        ) {
            Column(
                modifier = Modifier.padding(16.dp),
                verticalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween,
                ) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(10.dp),
                    ) {
                        TintedIconBadge(R.drawable.ic_route, size = 40.dp, iconSize = 20.dp)
                        Column {
                            Text(stringResource(R.string.routes), style = MaterialTheme.typography.titleMedium)
                        }
                    }
                    StatusBadge(
                        text = stringResource(recordingLabel),
                        tone = when {
                            waiting -> StatusTone.Warning
                            active != null -> StatusTone.Positive
                            else -> StatusTone.Neutral
                        },
                    )
                }

                Text(
                    stringResource(R.string.route_explanation),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )

                if (active != null) {
                    ActiveRouteBanner(active)
                    val manager = context.getSystemService(NotificationManager::class.java)
                    if (!manager.areNotificationsEnabled() ||
                        manager.getNotificationChannel(RouteService.CHANNEL)?.importance == NotificationManager.IMPORTANCE_NONE
                    ) {
                        val (bg, fg) = statusColors(StatusTone.Warning)
                        Surface(color = bg, shape = MaterialTheme.shapes.small, modifier = Modifier.fillMaxWidth()) {
                            Text(
                                stringResource(R.string.route_notifications_off),
                                style = MaterialTheme.typography.bodySmall,
                                color = fg,
                                modifier = Modifier.padding(10.dp),
                            )
                        }
                    }
                }

                if (notice != 0) {
                    val (bg, fg) = statusColors(StatusTone.Danger)
                    Surface(color = bg, shape = MaterialTheme.shapes.small, modifier = Modifier.fillMaxWidth()) {
                        Text(
                            stringResource(notice),
                            style = MaterialTheme.typography.bodySmall,
                            color = fg,
                            modifier = Modifier.padding(10.dp),
                        )
                    }
                }

                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    if (active == null && !automatic) {
                        Button(
                            onClick = {
                                val requested = mutableListOf<String>()
                                if (!RouteService.permitted(context)) {
                                    requested.add(Manifest.permission.ACCESS_COARSE_LOCATION)
                                    requested.add(Manifest.permission.ACCESS_FINE_LOCATION)
                                }
                                if (Build.VERSION.SDK_INT >= 33 &&
                                    context.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
                                ) {
                                    requested.add(Manifest.permission.POST_NOTIFICATIONS)
                                }
                                if (requested.isEmpty()) start() else permissions.launch(requested.toTypedArray())
                            },
                            modifier = Modifier.weight(1f),
                            shape = MaterialTheme.shapes.medium,
                        ) {
                            Icon(painterResource(R.drawable.ic_play), contentDescription = null, modifier = Modifier.size(18.dp))
                            Spacer(Modifier.width(6.dp))
                            Text(stringResource(R.string.route_start))
                        }
                    } else if (active != null) {
                        Button(
                            onClick = {
                                context.startService(Intent(context, RouteService::class.java).setAction(RouteService.PAUSE))
                            },
                            modifier = Modifier.weight(1f),
                            shape = MaterialTheme.shapes.medium,
                        ) {
                            Icon(painterResource(R.drawable.ic_pause), contentDescription = null, modifier = Modifier.size(18.dp))
                            Spacer(Modifier.width(6.dp))
                            Text(stringResource(R.string.route_pause))
                        }
                    }
                }

                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    FilledTonalButton(
                        onClick = { context.startActivity(Intent(context, RouteMapActivity::class.java)) },
                        modifier = Modifier.weight(1f),
                        shape = MaterialTheme.shapes.medium,
                        contentPadding = PaddingValues(horizontal = 12.dp, vertical = 10.dp),
                    ) {
                        Icon(painterResource(R.drawable.ic_map), contentDescription = null, modifier = Modifier.size(17.dp))
                        Spacer(Modifier.width(6.dp))
                        Text(stringResource(R.string.route_map), maxLines = 1, softWrap = false)
                    }
                    if (active == null) {
                        OutlinedButton(
                            onClick = { configure = true },
                            modifier = Modifier.weight(1f),
                            shape = MaterialTheme.shapes.medium,
                            contentPadding = PaddingValues(horizontal = 12.dp, vertical = 10.dp),
                        ) {
                            Icon(painterResource(R.drawable.ic_settings), contentDescription = null, modifier = Modifier.size(17.dp))
                            Spacer(Modifier.width(6.dp))
                            Text(stringResource(R.string.route_settings), maxLines = 1, softWrap = false)
                        }
                    }
                }
            }
        }

        RouteAutomationCard(automatic, automationStatus)

        // Route sync panel
        PhoneSyncPanel(
            dataset = PhoneDataset.Route,
            pendingCount = history::pendingCount,
            rejectedCount = history::rejectedCount,
            schedule = RouteUpload::schedule,
            setEnabled = RouteUpload::setEnabled,
        )

        OutlinedButton(onClick = { reviewWeek = true }, modifier = Modifier.fillMaxWidth()) {
            Text(stringResource(R.string.route_week_title))
        }

        // Recent sessions list
        Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
            SectionHeader(
                title = stringResource(R.string.route_sessions_title),
                actionLabel = if (active == null && recent.isNotEmpty()) stringResource(R.string.route_erase) else null,
                onAction = if (active == null && recent.isNotEmpty()) { { confirmErase = true } } else null,
            )
            if (recent.isEmpty()) {
                LifelineCard(
                    modifier = Modifier.fillMaxWidth(),
                    containerColor = MaterialTheme.colorScheme.surfaceContainerLow,
                ) {
                    Text(
                        stringResource(R.string.route_sessions_empty),
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                        modifier = Modifier.padding(16.dp),
                    )
                }
            } else {
                for (session in recent) key(session.id) {
                    RouteSessionCard(session)
                }
            }
        }
    }

    if (configure) {
        RouteSettingsDialog(onDismiss = { configure = false })
    }

    if (reviewWeek) RouteWeekDialog(history, dismiss = { reviewWeek = false }, openDay = { day ->
        reviewWeek = false
        context.startActivity(RouteMapActivity.forDay(context, day))
    })

    if (confirmErase) {
        AlertDialog(
            onDismissRequest = { confirmErase = false },
            title = { Text(stringResource(R.string.route_erase)) },
            text = { Text(stringResource(R.string.route_erase_detail)) },
            confirmButton = {
                Button(
                    onClick = {
                        scope.launch {
                            try {
                                history.eraseFinished()
                            } catch (_: SQLException) {
                                notice = R.string.route_storage_error
                            }
                        }
                        confirmErase = false
                    },
                    colors = ButtonDefaults.buttonColors(containerColor = MaterialTheme.colorScheme.error),
                ) {
                    Text(stringResource(R.string.route_erase_confirm))
                }
            },
            dismissButton = {
                TextButton(onClick = { confirmErase = false }) {
                    Text(stringResource(R.string.cancel))
                }
            },
        )
    }
}

@Composable
private fun rememberRouteAutomationEnabled(): State<Boolean> {
    val context = LocalContext.current
    val preferences = remember(context) { RouteAutomation.preferences(context) }
    val enabled = remember(preferences) { mutableStateOf(RouteAutomation.enabled(context)) }
    DisposableEffect(preferences) {
        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, _ ->
            enabled.value = RouteAutomation.enabled(context)
        }
        preferences.registerOnSharedPreferenceChangeListener(listener)
        enabled.value = RouteAutomation.enabled(context)
        onDispose { preferences.unregisterOnSharedPreferenceChangeListener(listener) }
    }
    return enabled
}

@Composable
private fun RouteAutomationCard(enabled: Boolean, status: RouteAutomationStatus) {
    val context = LocalContext.current
    val owner = LocalLifecycleOwner.current
    var configuring by rememberSaveable { mutableStateOf(false) }
    var issue by remember(context) { mutableStateOf(RouteAutomation.permissionIssue(context)) }
    DisposableEffect(owner, context) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) issue = RouteAutomation.permissionIssue(context)
        }
        owner.lifecycle.addObserver(observer)
        onDispose { owner.lifecycle.removeObserver(observer) }
    }

    val permissions = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {
        issue = RouteAutomation.permissionIssue(context)
    }
    fun appSettings() = context.startActivity(
        Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", context.packageName, null))
    )
    fun enableOrResume() {
        RouteAutomation.setEnabled(context, true)
        configuring = false
        RouteAutomation.start(context)
    }
    val detail = when (issue ?: status) {
        RouteAutomationStatus.Idle, RouteAutomationStatus.Interrupted ->
            if (enabled) R.string.route_automation_interrupted else R.string.route_automation_detail
        RouteAutomationStatus.Starting -> R.string.route_automation_starting
        RouteAutomationStatus.Recording -> R.string.route_automation_active
        RouteAutomationStatus.WaitingForLocation -> R.string.route_automation_waiting
        RouteAutomationStatus.LocationPermission -> R.string.route_automation_location_permission
        RouteAutomationStatus.BackgroundPermission -> R.string.route_automation_background_permission
        RouteAutomationStatus.NotificationsDisabled -> R.string.route_automation_notification_permission
        RouteAutomationStatus.LocationDisabled -> R.string.route_automation_location_disabled
        RouteAutomationStatus.StorageError -> R.string.route_storage_error
    }
    val setup = enabled || configuring
    val running = issue == null && status in listOf(
        RouteAutomationStatus.Starting, RouteAutomationStatus.Recording, RouteAutomationStatus.WaitingForLocation,
    )
    LifelineCard(modifier = Modifier.fillMaxWidth()) {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text(stringResource(R.string.route_automation_title), style = MaterialTheme.typography.titleMedium)
            Text(
                when {
                    !setup -> stringResource(R.string.route_automation_detail)
                    detail == R.string.route_automation_background_permission ->
                        stringResource(detail, context.packageManager.backgroundPermissionOptionLabel)
                    else -> stringResource(detail)
                },
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            when {
                !setup -> FilledTonalButton(onClick = { configuring = true }) {
                    Text(stringResource(R.string.route_automation_setup))
                }
                issue == RouteAutomationStatus.LocationPermission -> FilledTonalButton(onClick = {
                    permissions.launch(arrayOf(Manifest.permission.ACCESS_COARSE_LOCATION, Manifest.permission.ACCESS_FINE_LOCATION))
                }) { Text(stringResource(R.string.route_automation_grant_location)) }
                issue == RouteAutomationStatus.BackgroundPermission -> FilledTonalButton(onClick = { appSettings() }) {
                    Text(stringResource(R.string.route_automation_open_settings))
                }
                issue == RouteAutomationStatus.NotificationsDisabled -> FilledTonalButton(onClick = {
                    if (Build.VERSION.SDK_INT >= 33 &&
                        context.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
                    ) permissions.launch(arrayOf(Manifest.permission.POST_NOTIFICATIONS))
                    else context.startActivity(Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS).putExtra(Settings.EXTRA_APP_PACKAGE, context.packageName))
                }) { Text(stringResource(R.string.route_automation_grant_notifications)) }
                !running -> Button(onClick = { enableOrResume() }) {
                    Text(stringResource(if (enabled) R.string.route_automation_resume else R.string.route_automation_enable))
                }
            }
            if (setup && issue in listOf(RouteAutomationStatus.LocationPermission, RouteAutomationStatus.NotificationsDisabled)) {
                TextButton(onClick = { appSettings() }) { Text(stringResource(R.string.route_automation_open_settings)) }
            }
            if (enabled && !running) TextButton(onClick = {
                RouteAutomation.setEnabled(context, false)
                configuring = false
                context.startService(Intent(context, RouteService::class.java).setAction(RouteService.PAUSE))
            }) { Text(stringResource(R.string.route_automation_disable)) }
            if (configuring && !enabled) TextButton(onClick = { configuring = false }) {
                Text(stringResource(R.string.cancel))
            }
        }
    }
}

@Composable
private fun ActiveRouteBanner(session: RouteSession) {
    val formatter = remember(session.zone) {
        DateTimeFormatter.ofLocalizedTime(FormatStyle.SHORT).withZone(ZoneId.of(session.zone))
    }
    val lastActivity = session.lastReceived ?: session.startedAt
    val gapAfterMillis = (2 * session.intervalSeconds + 30) * 1000L
    val now by produceState(System.currentTimeMillis()) {
        while (true) {
            value = System.currentTimeMillis()
            delay(15_000)
        }
    }
    val missingFix = now - lastActivity > gapAfterMillis

    Surface(
        color = MaterialTheme.colorScheme.primaryContainer.copy(alpha = 0.45f),
        shape = MaterialTheme.shapes.medium,
        modifier = Modifier.fillMaxWidth(),
    ) {
        Column(
            modifier = Modifier.padding(12.dp),
            verticalArrangement = Arrangement.spacedBy(4.dp),
        ) {
            Text(
                stringResource(
                    R.string.route_cadence,
                    stringResource(profileLabel(RouteProfile.valueOf(session.profile))),
                    session.intervalSeconds,
                ),
                style = MaterialTheme.typography.titleSmall,
                color = MaterialTheme.colorScheme.onPrimaryContainer,
            )
            Text(
                stringResource(R.string.route_counts, session.pointCount, session.gapCount),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onPrimaryContainer.copy(alpha = 0.85f),
            )
            session.lastReceived?.let {
                Text(
                    stringResource(R.string.route_last_fix, formatter.format(Instant.ofEpochMilli(it))),
                    style = MaterialTheme.typography.labelSmall,
                    color = MaterialTheme.colorScheme.onPrimaryContainer.copy(alpha = 0.8f),
                )
            }
            if (missingFix) {
                Text(
                    stringResource(R.string.route_missing_fix),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.error,
                )
            }
        }
    }
}

@Composable
private fun RouteSessionCard(session: RouteSession) {
    val formatter = remember(session.zone) {
        DateTimeFormatter.ofLocalizedDateTime(FormatStyle.SHORT).withZone(ZoneId.of(session.zone))
    }
    fun format(time: Long) = formatter.format(Instant.ofEpochMilli(time))
    val (statusLabel, statusTone) = when (session.endReason) {
        null -> R.string.route_active to StatusTone.Positive
        "paused" -> R.string.route_paused to StatusTone.Neutral
        "permission" -> R.string.route_permission to StatusTone.Danger
        "unavailable" -> R.string.route_unavailable to StatusTone.Warning
        "reboot" -> R.string.route_reboot to StatusTone.Warning
        "storage" -> R.string.save_failed to StatusTone.Danger
        else -> R.string.route_interrupted to StatusTone.Warning
    }
    val times = listOfNotNull(format(session.startedAt), session.endedAt?.let(::format)).joinToString(" – ")
    val lastActivity = session.lastReceived ?: session.startedAt
    val gapAfterMillis = (2 * session.intervalSeconds + 30) * 1000L
    val trailingGap = session.endedAt != null && session.endedAt - lastActivity > gapAfterMillis

    LifelineCard(modifier = Modifier.fillMaxWidth()) {
        Column(
            modifier = Modifier.padding(14.dp),
            verticalArrangement = Arrangement.spacedBy(6.dp),
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(times, style = MaterialTheme.typography.titleSmall, modifier = Modifier.weight(1f))
                StatusBadge(text = stringResource(statusLabel), tone = statusTone)
            }
            Text(
                stringResource(R.string.route_counts, session.pointCount, session.gapCount + if (trailingGap) 1 else 0),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            session.lastReceived?.let {
                Text(
                    stringResource(R.string.route_last_fix, format(it)),
                    style = MaterialTheme.typography.labelSmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
        }
    }
}

private fun profileLabel(profile: RouteProfile) = when (profile) {
    RouteProfile.MOVING -> R.string.route_moving
    RouteProfile.BALANCED -> R.string.route_balanced
    RouteProfile.STATIONARY -> R.string.route_stationary
    RouteProfile.SAVER -> R.string.route_saver
}

@Composable
private fun RouteSettingsDialog(onDismiss: () -> Unit) {
    val context = LocalContext.current
    val saved = remember { RouteSettings.load(context) }
    val motionSupported = remember(context) { RouteMotionSignal.supported(context) }
    var wakeOnMotion by rememberSaveable { mutableStateOf(saved.wakeOnMotion) }
    var fields by rememberSaveable {
        mutableStateOf(
            arrayOf(saved.moving, saved.balanced, saved.stationary, saved.saver, saved.lowBattery, saved.balancedBattery)
                .map(Int::toString)
                .toTypedArray()
        )
    }
    val labels = RouteProfile.entries.map(::profileLabel) + listOf(R.string.route_low_threshold, R.string.route_balanced_threshold)
    val numbers = fields.map { it.toIntOrNull() ?: -1 }
    val next = RouteSettings(numbers[0], numbers[1], numbers[2], numbers[3], numbers[4], numbers[5], wakeOnMotion)

    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.route_settings)) },
        text = {
            Column(
                modifier = Modifier.fillMaxWidth().verticalScroll(rememberScrollState()),
                verticalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                Text(
                    stringResource(R.string.route_settings_hint),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
                labels.forEachIndexed { index, label ->
                    OutlinedTextField(
                        value = fields[index],
                        onValueChange = { text -> fields = fields.copyOf().also { it[index] = text } },
                        label = { Text(stringResource(label)) },
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth(),
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                    )
                }
                Row(
                    Modifier.fillMaxWidth().toggleable(wakeOnMotion && motionSupported, enabled = motionSupported, role = Role.Switch) { wakeOnMotion = it },
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text(stringResource(R.string.route_wake_on_motion), modifier = Modifier.weight(1f))
                    Switch(checked = wakeOnMotion && motionSupported, onCheckedChange = null, enabled = motionSupported)
                }
                Text(stringResource(if (motionSupported) R.string.route_wake_on_motion_detail else R.string.route_wake_on_motion_unavailable),
                    style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                if (!next.valid()) {
                    Text(
                        stringResource(R.string.route_settings_invalid),
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.error,
                    )
                }
            }
        },
        confirmButton = {
            Button(
                enabled = next.valid(),
                onClick = { next.save(context); onDismiss() },
            ) {
                Text(stringResource(R.string.route_settings_save))
            }
        },
        dismissButton = {
            TextButton(onClick = onDismiss) {
                Text(stringResource(R.string.cancel))
            }
        },
    )
}
