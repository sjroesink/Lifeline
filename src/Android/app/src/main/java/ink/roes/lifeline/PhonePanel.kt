package ink.roes.lifeline

import android.content.SharedPreferences
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

@Composable
internal fun PhonePanel(
    pendingCount: Int = 0,
    rejectedCount: Int = 0,
    onSynced: (() -> Unit)? = null,
) {
    val context = LocalContext.current.applicationContext
    val phone = remember { PhoneConnection(context) }
    val scope = rememberCoroutineScope()
    var paired by remember { mutableStateOf(phone.isPaired) }
    var address by remember { mutableStateOf(phone.origin ?: "") }
    var code by remember { mutableStateOf("") }
    var busy by remember { mutableStateOf(false) }
    var failed by remember { mutableStateOf(false) }

    DisposableEffect(phone) {
        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, _ ->
            paired = phone.isPaired
            phone.origin?.let { address = it }
        }
        phone.preferences.registerOnSharedPreferenceChangeListener(listener)
        paired = phone.isPaired
        onDispose { phone.preferences.unregisterOnSharedPreferenceChangeListener(listener) }
    }

    LifelineCard(modifier = Modifier.fillMaxWidth()) {
        Column(
            modifier = Modifier.padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                Row(
                    modifier = Modifier.weight(1f),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    TintedIconBadge(R.drawable.ic_sync, size = 38.dp, iconSize = 19.dp)
                    Column {
                        Text(stringResource(R.string.settings_connection_title), style = MaterialTheme.typography.titleMedium)
                        Text(
                            stringResource(R.string.settings_connection_subtitle),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                }
                StatusBadge(
                    text = stringResource(if (paired) R.string.settings_paired_badge else R.string.settings_unpaired_badge),
                    tone = if (paired) StatusTone.Positive else StatusTone.Warning,
                )
            }

            if (paired) {
                Surface(
                    color = MaterialTheme.colorScheme.surfaceContainerLow,
                    shape = MaterialTheme.shapes.medium,
                    modifier = Modifier.fillMaxWidth(),
                ) {
                    Column(
                        modifier = Modifier.padding(12.dp),
                        verticalArrangement = Arrangement.spacedBy(4.dp),
                    ) {
                        Text(
                            stringResource(R.string.phone_connected, phone.origin.orEmpty()),
                            style = MaterialTheme.typography.titleSmall,
                        )
                        Text(
                            stringResource(R.string.pending_entries, pendingCount),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                        if (rejectedCount > 0) {
                            Text(
                                stringResource(R.string.rejected_entries, rejectedCount),
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.error,
                            )
                        }
                    }
                }
                Button(
                    onClick = {
                        JournalUpload.schedule(context)
                        RouteUpload.schedule(context)
                        ScreenUpload.schedule(context)
                        onSynced?.invoke()
                    },
                    modifier = Modifier.fillMaxWidth(),
                    shape = MaterialTheme.shapes.medium,
                ) {
                    Icon(painterResource(R.drawable.ic_sync), contentDescription = null, modifier = Modifier.size(18.dp))
                    Spacer(Modifier.width(8.dp))
                    Text(stringResource(R.string.sync_now))
                }
            } else {
                Text(
                    stringResource(R.string.pair_hint),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
                OutlinedTextField(
                    value = address,
                    onValueChange = { address = it },
                    singleLine = true,
                    enabled = phone.origin == null && !busy,
                    modifier = Modifier.fillMaxWidth(),
                    label = { Text(stringResource(R.string.server_address)) },
                )
                OutlinedTextField(
                    value = code,
                    onValueChange = { code = it },
                    singleLine = true,
                    enabled = !busy,
                    modifier = Modifier.fillMaxWidth(),
                    label = { Text(stringResource(R.string.pair_code)) },
                )
                if (failed) {
                    val (bg, fg) = statusColors(StatusTone.Danger)
                    Surface(color = bg, shape = MaterialTheme.shapes.small, modifier = Modifier.fillMaxWidth()) {
                        Text(
                            stringResource(R.string.pair_failed),
                            style = MaterialTheme.typography.bodySmall,
                            color = fg,
                            modifier = Modifier.padding(10.dp),
                        )
                    }
                }
                Button(
                    enabled = !busy && address.isNotBlank() && code.trim().length == 12,
                    modifier = Modifier.fillMaxWidth(),
                    shape = MaterialTheme.shapes.medium,
                    onClick = {
                        busy = true
                        failed = false
                        scope.launch {
                            try {
                                withContext(Dispatchers.IO) { phone.pair(address, code) }
                                code = ""
                                JournalUpload.schedule(context)
                                RouteUpload.schedule(context)
                                ScreenUpload.schedule(context)
                                onSynced?.invoke()
                            } catch (e: CancellationException) {
                                throw e
                            } catch (_: Exception) {
                                failed = true
                            } finally {
                                busy = false
                            }
                        }
                    },
                ) {
                    if (busy) {
                        CircularProgressIndicator(
                            modifier = Modifier.size(18.dp),
                            strokeWidth = 2.dp,
                            color = MaterialTheme.colorScheme.onPrimary,
                        )
                        Spacer(Modifier.width(8.dp))
                    }
                    Text(stringResource(R.string.pair_and_send))
                }
            }
        }
    }
}
