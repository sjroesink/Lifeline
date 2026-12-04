package ink.roes.lifeline

import android.app.Activity
import android.content.Intent
import android.content.SharedPreferences
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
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
    incomingQr: PairingQrPayload? = null,
    onConsumeQr: () -> Unit = {},
    onMessage: (String) -> Unit = {},
    onSynced: (() -> Unit)? = null,
) {
    val activityContext = LocalContext.current
    val context = activityContext.applicationContext
    val phone = remember { PhoneConnection(context) }
    val scope = rememberCoroutineScope()
    var paired by remember { mutableStateOf(phone.isPaired) }
    var address by remember { mutableStateOf(phone.origin ?: "") }
    var code by remember { mutableStateOf("") }
    var busy by remember { mutableStateOf(false) }
    var failed by remember { mutableStateOf(false) }
    var originMismatch by remember { mutableStateOf(false) }
    var pendingConfirm by remember { mutableStateOf<PairingQrPayload?>(null) }

    DisposableEffect(phone) {
        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, _ ->
            paired = phone.isPaired
            phone.origin?.let { address = it }
        }
        phone.preferences.registerOnSharedPreferenceChangeListener(listener)
        paired = phone.isPaired
        onDispose { phone.preferences.unregisterOnSharedPreferenceChangeListener(listener) }
    }

    fun handleQrPayload(payload: PairingQrPayload) {
        failed = false
        originMismatch = false
        if (phone.isPaired) {
            onMessage(context.getString(R.string.pair_qr_already_paired, phone.origin.orEmpty()))
            return
        }
        val lockedOrigin = phone.origin
        if (lockedOrigin != null && lockedOrigin != payload.origin) {
            originMismatch = true
            return
        }
        address = payload.origin
        code = payload.code
        pendingConfirm = payload
    }

    LaunchedEffect(incomingQr) {
        if (incomingQr != null) {
            handleQrPayload(incomingQr)
            onConsumeQr()
        }
    }

    val scanLauncher = rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
        if (result.resultCode == Activity.RESULT_OK) {
            val origin = result.data?.getStringExtra(QrScanActivity.EXTRA_ORIGIN)
            val scannedCode = result.data?.getStringExtra(QrScanActivity.EXTRA_CODE)
            if (origin != null && scannedCode != null) {
                handleQrPayload(PairingQrPayload(origin, scannedCode))
            }
        }
    }

    fun performPair(targetOrigin: String, targetCode: String) {
        if (busy) return
        busy = true
        failed = false
        originMismatch = false
        scope.launch {
            try {
                withContext(Dispatchers.IO) { phone.pair(targetOrigin, targetCode) }
                code = ""
                pendingConfirm = null
                JournalUpload.schedule(context)
                RouteUpload.schedule(context)
                ScreenUpload.schedule(context)
                onMessage(context.getString(R.string.phone_connected, phone.origin ?: targetOrigin))
                onSynced?.invoke()
            } catch (e: CancellationException) {
                throw e
            } catch (_: Exception) {
                failed = true
                pendingConfirm = null
            } finally {
                busy = false
            }
        }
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

                // Primary QR scan CTA
                Button(
                    enabled = !busy,
                    onClick = { scanLauncher.launch(Intent(activityContext, QrScanActivity::class.java)) },
                    modifier = Modifier.fillMaxWidth(),
                    shape = MaterialTheme.shapes.medium,
                ) {
                    Icon(painterResource(R.drawable.ic_qr_code), contentDescription = null, modifier = Modifier.size(19.dp))
                    Spacer(Modifier.width(8.dp))
                    Text(stringResource(R.string.pair_qr_scan))
                }

                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    HorizontalDivider(modifier = Modifier.weight(1f), color = MaterialTheme.colorScheme.outlineVariant)
                    Text(
                        stringResource(R.string.pair_qr_manual_divider),
                        style = MaterialTheme.typography.labelSmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                    HorizontalDivider(modifier = Modifier.weight(1f), color = MaterialTheme.colorScheme.outlineVariant)
                }

                OutlinedTextField(
                    value = address,
                    onValueChange = { address = it; originMismatch = false },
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
                if (originMismatch && phone.origin != null) {
                    val (bg, fg) = statusColors(StatusTone.Danger)
                    Surface(color = bg, shape = MaterialTheme.shapes.small, modifier = Modifier.fillMaxWidth()) {
                        Text(
                            stringResource(R.string.pair_qr_wrong_origin, phone.origin.orEmpty()),
                            style = MaterialTheme.typography.bodySmall,
                            color = fg,
                            modifier = Modifier.padding(10.dp),
                        )
                    }
                }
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
                OutlinedButton(
                    enabled = !busy && address.isNotBlank() && code.trim().length == 12,
                    modifier = Modifier.fillMaxWidth(),
                    shape = MaterialTheme.shapes.medium,
                    onClick = { performPair(address, code) },
                ) {
                    if (busy) {
                        CircularProgressIndicator(modifier = Modifier.size(18.dp), strokeWidth = 2.dp)
                        Spacer(Modifier.width(8.dp))
                    }
                    Text(stringResource(R.string.pair_and_send))
                }
            }
        }
    }

    pendingConfirm?.let { scanned ->
        AlertDialog(
            onDismissRequest = { if (!busy) pendingConfirm = null },
            title = {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    TintedIconBadge(R.drawable.ic_qr_code, size = 34.dp, iconSize = 18.dp)
                    Text(stringResource(R.string.pair_qr_confirm_title), style = MaterialTheme.typography.titleLarge)
                }
            },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text(stringResource(R.string.pair_qr_confirm_body, scanned.origin))
                    Surface(
                        color = MaterialTheme.colorScheme.surfaceContainerLow,
                        shape = MaterialTheme.shapes.small,
                        modifier = Modifier.fillMaxWidth(),
                    ) {
                        Column(
                            modifier = Modifier.padding(10.dp),
                            verticalArrangement = Arrangement.spacedBy(2.dp),
                        ) {
                            Text(scanned.origin, style = MaterialTheme.typography.titleSmall)
                            Text(
                                scanned.code,
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant,
                            )
                        }
                    }
                }
            },
            confirmButton = {
                Button(
                    enabled = !busy,
                    onClick = { performPair(scanned.origin, scanned.code) },
                ) {
                    if (busy) {
                        CircularProgressIndicator(
                            modifier = Modifier.size(16.dp),
                            strokeWidth = 2.dp,
                            color = MaterialTheme.colorScheme.onPrimary,
                        )
                        Spacer(Modifier.width(8.dp))
                    }
                    Text(stringResource(R.string.pair_and_send))
                }
            },
            dismissButton = {
                TextButton(enabled = !busy, onClick = { pendingConfirm = null }) {
                    Text(stringResource(R.string.cancel))
                }
            },
        )
    }
}
