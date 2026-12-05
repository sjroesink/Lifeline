package ink.roes.lifeline

import android.content.ActivityNotFoundException
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.provider.Settings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.launch

@Composable
internal fun ScreenPanel() {
    val context = LocalContext.current
    val history = remember(context) { JournalDatabase.open(context).screens() }
    val cursor by remember(history) { history.status() }.collectAsState(initial = null)
    val recent by remember(history) { history.recent() }.collectAsState(initial = emptyList())
    val owner = LocalLifecycleOwner.current
    var allowed by remember { mutableStateOf(ScreenCapture.allowed(context)) }
    val scope = rememberCoroutineScope()
    var confirm by rememberSaveable { mutableStateOf(false) }
    var notice by remember { mutableIntStateOf(0) }
    var busy by remember { mutableStateOf(false) }

    DisposableEffect(owner, context) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) {
                allowed = ScreenCapture.allowed(context)
                if (!allowed) scope.launch {
                    val previous = history.cursor()
                    if (previous != null && !ScreenCapture.allowed(context)) history.stopSession(previous.session)
                }
            }
        }
        owner.lifecycle.addObserver(observer)
        onDispose { owner.lifecycle.removeObserver(observer) }
    }

    fun change(action: suspend () -> Unit) {
        if (busy) return
        busy = true
        scope.launch {
            try {
                action()
                notice = 0
            } catch (e: CancellationException) {
                throw e
            } catch (_: Exception) {
                notice = R.string.screen_failed
            } finally {
                busy = false
            }
        }
    }

    val settings = rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) {
        allowed = ScreenCapture.allowed(context)
    }
    fun openSettings(intent: Intent, fallback: Int) {
        try {
            settings.launch(intent)
            notice = 0
        } catch (_: ActivityNotFoundException) {
            notice = fallback
        }
    }

    val formatter = remember {
        DateTimeFormatter.ofLocalizedDateTime(FormatStyle.SHORT, FormatStyle.MEDIUM).withZone(ZoneId.systemDefault())
    }

    Column(verticalArrangement = Arrangement.spacedBy(14.dp)) {
        // Hero screen-time status card
        LifelineCard(
            modifier = Modifier.fillMaxWidth(),
            borderColor = if (cursor != null) MaterialTheme.colorScheme.primary.copy(alpha = 0.45f)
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
                        TintedIconBadge(R.drawable.ic_screen, size = 40.dp, iconSize = 20.dp)
                        Column {
                            Text(stringResource(R.string.screen_title), style = MaterialTheme.typography.titleMedium)
                            cursor?.let {
                                Text(
                                    stringResource(R.string.screen_checked, formatter.format(Instant.ofEpochMilli(it.nextMs))),
                                    style = MaterialTheme.typography.labelSmall,
                                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                                )
                            }
                        }
                    }
                    StatusBadge(
                        text = stringResource(
                            when {
                                !allowed -> R.string.screen_status_needs_access
                                cursor != null -> R.string.route_active
                                else -> R.string.screen_status_idle
                            }
                        ),
                        tone = when {
                            !allowed -> StatusTone.Warning
                            cursor != null -> StatusTone.Positive
                            else -> StatusTone.Neutral
                        },
                    )
                }

                Text(
                    stringResource(R.string.screen_detail),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )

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

                if (!allowed) {
                    Button(
                        onClick = {
                            openSettings(Intent(Settings.ACTION_USAGE_ACCESS_SETTINGS), R.string.screen_settings_missing)
                        },
                        modifier = Modifier.fillMaxWidth(),
                        shape = MaterialTheme.shapes.medium,
                    ) {
                        Text(stringResource(R.string.screen_permission))
                    }
                    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                        Text(
                            stringResource(R.string.screen_restricted_settings_help),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                        OutlinedButton(
                            onClick = {
                                val appInfo = Intent(
                                    Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                                    Uri.fromParts("package", context.packageName, null),
                                )
                                openSettings(appInfo, R.string.screen_app_info_missing)
                            },
                            modifier = Modifier.fillMaxWidth(),
                            shape = MaterialTheme.shapes.medium,
                        ) {
                            Text(stringResource(R.string.screen_open_app_info))
                        }
                    }
                } else if (cursor == null) {
                    Button(
                        enabled = !busy,
                        onClick = { change { ScreenCapture.start(context) } },
                        modifier = Modifier.fillMaxWidth(),
                        shape = MaterialTheme.shapes.medium,
                    ) {
                        Icon(painterResource(R.drawable.ic_play), contentDescription = null, modifier = Modifier.size(18.dp))
                        Spacer(Modifier.width(6.dp))
                        Text(stringResource(R.string.screen_start))
                    }
                } else {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(10.dp),
                    ) {
                        Button(
                            enabled = !busy,
                            onClick = { change { ScreenCapture.pause(context) } },
                            modifier = Modifier.weight(1f),
                            shape = MaterialTheme.shapes.medium,
                        ) {
                            Icon(painterResource(R.drawable.ic_pause), contentDescription = null, modifier = Modifier.size(18.dp))
                            Spacer(Modifier.width(6.dp))
                            Text(stringResource(R.string.screen_pause))
                        }
                        FilledTonalButton(
                            onClick = { ScreenCapture.collect(context) },
                            shape = MaterialTheme.shapes.medium,
                        ) {
                            Text(stringResource(R.string.screen_collect))
                        }
                    }
                }
            }
        }

        // Screen time sync panel
        PhoneSyncPanel(
            dataset = PhoneDataset.Screen,
            pendingCount = history::pendingCount,
            rejectedCount = history::rejectedCount,
            schedule = ScreenUpload::schedule,
            setEnabled = ScreenUpload::setEnabled,
        )

        // Recent intervals
        Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
            SectionHeader(
                title = stringResource(R.string.screen_intervals_title),
                actionLabel = if (cursor == null && recent.isNotEmpty()) stringResource(R.string.screen_erase) else null,
                onAction = if (cursor == null && recent.isNotEmpty() && !busy) { { confirm = true } } else null,
            )
            if (recent.isEmpty()) {
                LifelineCard(
                    modifier = Modifier.fillMaxWidth(),
                    containerColor = MaterialTheme.colorScheme.surfaceContainerLow,
                ) {
                    Text(
                        stringResource(R.string.screen_empty),
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                        modifier = Modifier.padding(16.dp),
                    )
                }
            } else {
                for (row in recent) {
                    val durationSec = ((row.endMs - row.startMs) / 1000L).coerceAtLeast(0L)
                    val durationText = if (durationSec >= 60L) {
                        stringResource(R.string.duration_minutes, durationSec / 60L)
                    } else {
                        stringResource(R.string.duration_seconds, durationSec)
                    }
                    LifelineCard(modifier = Modifier.fillMaxWidth()) {
                        Row(
                            modifier = Modifier.fillMaxWidth().padding(horizontal = 14.dp, vertical = 12.dp),
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.SpaceBetween,
                        ) {
                            Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                                StatusBadge(
                                    text = stringResource(if (row.interactive) R.string.screen_on else R.string.screen_off),
                                    tone = if (row.interactive) StatusTone.Positive else StatusTone.Neutral,
                                )
                                Text(
                                    formatter.format(Instant.ofEpochMilli(row.startMs)) + " – " +
                                        formatter.format(Instant.ofEpochMilli(row.endMs)),
                                    style = MaterialTheme.typography.bodySmall,
                                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                                )
                            }
                            Text(
                                durationText,
                                style = MaterialTheme.typography.titleSmall,
                                color = MaterialTheme.colorScheme.onSurface,
                            )
                        }
                    }
                }
            }
        }
    }

    if (confirm) {
        AlertDialog(
            onDismissRequest = { confirm = false },
            title = { Text(stringResource(R.string.screen_erase)) },
            text = { Text(stringResource(R.string.screen_erase_detail)) },
            confirmButton = {
                Button(
                    onClick = { confirm = false; change { history.clear() } },
                    colors = ButtonDefaults.buttonColors(containerColor = MaterialTheme.colorScheme.error),
                ) {
                    Text(stringResource(R.string.screen_erase_confirm))
                }
            },
            dismissButton = {
                TextButton(onClick = { confirm = false }) {
                    Text(stringResource(R.string.cancel))
                }
            },
        )
    }
}
