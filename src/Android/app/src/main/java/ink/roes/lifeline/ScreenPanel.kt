package ink.roes.lifeline

import android.content.ActivityNotFoundException
import android.content.Intent
import android.provider.Settings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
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
    var expanded by rememberSaveable { mutableStateOf(false) }
    OutlinedButton(onClick = { expanded = !expanded }) {
        Text(stringResource(if (cursor == null) R.string.screen_title else R.string.screen_active))
    }
    val owner = LocalLifecycleOwner.current
    var allowed by remember { mutableStateOf(ScreenCapture.allowed(context)) }
    val scope = rememberCoroutineScope()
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
    if (!expanded) return
    val recent by remember(history) { history.recent() }.collectAsState(initial = emptyList())
    var confirm by rememberSaveable { mutableStateOf(false) }
    var notice by remember { mutableIntStateOf(0) }
    var busy by remember { mutableStateOf(false) }
    fun change(action: suspend () -> Unit) {
        if (busy) return
        busy = true
        scope.launch {
            try { action(); notice = 0 }
            catch (e: CancellationException) { throw e }
            catch (_: Exception) { notice = R.string.screen_failed }
            finally { busy = false }
        }
    }
    val settings = rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) {
        allowed = ScreenCapture.allowed(context)
    }
    Text(stringResource(R.string.screen_detail))
    PhoneSyncPanel(PhoneDataset.Screen, history::pendingCount, history::rejectedCount,
        ScreenUpload::schedule, ScreenUpload::setEnabled)
    if (!allowed) {
        OutlinedButton(onClick = {
            try { settings.launch(Intent(Settings.ACTION_USAGE_ACCESS_SETTINGS)) }
            catch (_: ActivityNotFoundException) { notice = R.string.screen_settings_missing }
        }) { Text(stringResource(R.string.screen_permission)) }
    } else if (cursor == null) {
        Button(enabled = !busy, onClick = { change { ScreenCapture.start(context) } }) {
            Text(stringResource(R.string.screen_start))
        }
    } else {
        Button(enabled = !busy, onClick = { change { ScreenCapture.pause(context) } }) {
            Text(stringResource(R.string.screen_pause))
        }
        TextButton(onClick = { ScreenCapture.collect(context) }) { Text(stringResource(R.string.screen_collect)) }
    }
    val formatter = DateTimeFormatter.ofLocalizedDateTime(FormatStyle.SHORT, FormatStyle.MEDIUM)
        .withZone(ZoneId.systemDefault())
    cursor?.let { Text(stringResource(R.string.screen_checked, formatter.format(Instant.ofEpochMilli(it.nextMs)))) }
    if (recent.isEmpty()) Text(stringResource(R.string.screen_empty))
    for (row in recent) Text(stringResource(R.string.screen_period,
        stringResource(if (row.interactive) R.string.screen_on else R.string.screen_off),
        formatter.format(Instant.ofEpochMilli(row.startMs)), formatter.format(Instant.ofEpochMilli(row.endMs))))
    if (notice != 0) Text(stringResource(notice))
    if (cursor == null && recent.isNotEmpty())
        TextButton(enabled = !busy, onClick = { confirm = true }) { Text(stringResource(R.string.screen_erase)) }
    if (confirm) AlertDialog(onDismissRequest = { confirm = false }, title = { Text(stringResource(R.string.screen_erase)) },
        text = { Text(stringResource(R.string.screen_erase_detail)) },
        confirmButton = { TextButton(onClick = { confirm = false; change { history.clear() } }) {
            Text(stringResource(R.string.screen_erase_confirm))
        } }, dismissButton = { TextButton(onClick = { confirm = false }) { Text(stringResource(R.string.cancel)) } })
}
