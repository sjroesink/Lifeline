package ink.roes.lifeline

import android.content.Context
import android.content.SharedPreferences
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
import kotlinx.coroutines.flow.Flow

internal enum class PhoneDataset(
    val titleLabel: Int,
    val enabledKey: String,
    val identityKey: String,
    val enableLabel: Int,
    val disableLabel: Int,
    val confirmLabel: Int,
    val consentLabel: Int,
    val waitingLabel: Int,
    val identityLabel: Int,
    val pairLabel: Int,
) {
    Route(
        titleLabel = R.string.route_sync_title,
        enabledKey = RouteUpload.ENABLED,
        identityKey = RouteUpload.IDENTITY_ERROR,
        enableLabel = R.string.route_sync_enable,
        disableLabel = R.string.route_sync_disable,
        confirmLabel = R.string.route_sync_confirm,
        consentLabel = R.string.route_sync_consent,
        waitingLabel = R.string.route_waiting,
        identityLabel = R.string.route_identity_error,
        pairLabel = R.string.route_pair_first,
    ),
    Screen(
        titleLabel = R.string.screen_sync_title,
        enabledKey = ScreenUpload.ENABLED,
        identityKey = ScreenUpload.IDENTITY_ERROR,
        enableLabel = R.string.screen_sync_enable,
        disableLabel = R.string.screen_sync_disable,
        confirmLabel = R.string.screen_sync_confirm,
        consentLabel = R.string.screen_sync_consent,
        waitingLabel = R.string.screen_waiting,
        identityLabel = R.string.screen_identity_error,
        pairLabel = R.string.screen_pair_first,
    ),
}

@Composable
internal fun PhoneSyncPanel(
    dataset: PhoneDataset,
    pendingCount: (String) -> Flow<Int>,
    rejectedCount: (String) -> Flow<Int>,
    schedule: (Context) -> Unit,
    setEnabled: (Context, Boolean) -> Unit,
) {
    val context = LocalContext.current
    val phone = remember { PhoneConnection(context.applicationContext) }
    val prefs = phone.preferences
    var credential by remember { mutableStateOf(prefs.getString("credential", null)) }
    var enabled by remember { mutableStateOf(prefs.getBoolean(dataset.enabledKey, false)) }
    var identityError by remember { mutableStateOf(prefs.getBoolean(dataset.identityKey, false)) }
    var confirm by rememberSaveable { mutableStateOf(false) }

    DisposableEffect(prefs) {
        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, _ ->
            credential = prefs.getString("credential", null)
            enabled = prefs.getBoolean(dataset.enabledKey, false)
            identityError = prefs.getBoolean(dataset.identityKey, false)
        }
        prefs.registerOnSharedPreferenceChangeListener(listener)
        onDispose { prefs.unregisterOnSharedPreferenceChangeListener(listener) }
    }

    LifelineCard(
        modifier = Modifier.fillMaxWidth(),
        containerColor = MaterialTheme.colorScheme.surface,
    ) {
        Column(
            modifier = Modifier.padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp),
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
                    TintedIconBadge(R.drawable.ic_sync, size = 34.dp, iconSize = 17.dp)
                    Text(stringResource(dataset.titleLabel), style = MaterialTheme.typography.titleSmall)
                }
                StatusBadge(
                    text = stringResource(
                        when {
                            credential == null -> R.string.settings_unpaired_badge
                            enabled -> R.string.settings_paired_badge
                            else -> R.string.route_status_idle
                        }
                    ),
                    tone = when {
                        credential == null -> StatusTone.Neutral
                        enabled -> StatusTone.Positive
                        else -> StatusTone.Neutral
                    },
                )
            }

            if (enabled) {
                if (credential != null) {
                    val grant = remember(credential) { PhoneConnection.receiptKey(requireNotNull(credential)) }
                    val pending by remember(grant) { pendingCount(grant) }.collectAsState(initial = 0)
                    val refused by remember(grant) { rejectedCount(grant) }.collectAsState(initial = 0)
                    Text(
                        stringResource(dataset.waitingLabel, pending, refused),
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                    if (identityError) {
                        val (bg, fg) = statusColors(StatusTone.Danger)
                        Surface(color = bg, shape = MaterialTheme.shapes.small, modifier = Modifier.fillMaxWidth()) {
                            Text(
                                stringResource(dataset.identityLabel),
                                style = MaterialTheme.typography.bodySmall,
                                color = fg,
                                modifier = Modifier.padding(10.dp),
                            )
                        }
                    }
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        FilledTonalButton(onClick = { schedule(context) }) {
                            Icon(painterResource(R.drawable.ic_sync), contentDescription = null, modifier = Modifier.size(16.dp))
                            Spacer(Modifier.width(6.dp))
                            Text(stringResource(R.string.sync_now))
                        }
                        OutlinedButton(onClick = { setEnabled(context, false) }) {
                            Text(stringResource(dataset.disableLabel))
                        }
                    }
                } else {
                    Text(
                        stringResource(dataset.pairLabel),
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                    OutlinedButton(onClick = { setEnabled(context, false) }) {
                        Text(stringResource(dataset.disableLabel))
                    }
                }
            } else if (credential != null) {
                OutlinedButton(onClick = { confirm = true }) {
                    Text(stringResource(dataset.enableLabel))
                }
            } else {
                Text(
                    stringResource(dataset.pairLabel),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
        }
    }

    if (confirm && credential != null) {
        AlertDialog(
            onDismissRequest = { confirm = false },
            title = { Text(stringResource(dataset.enableLabel)) },
            text = { Text(stringResource(dataset.consentLabel, phone.origin.orEmpty())) },
            confirmButton = {
                Button(onClick = {
                    if (phone.isPaired) setEnabled(context, true)
                    confirm = false
                }) {
                    Text(stringResource(dataset.confirmLabel))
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
