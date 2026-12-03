package ink.roes.lifeline

import android.content.SharedPreferences
import androidx.compose.material3.Button
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

@Composable
internal fun PhonePanel() {
    val context = LocalContext.current.applicationContext
    val phone = remember { PhoneConnection(context) }
    val scope = rememberCoroutineScope()
    var paired by remember { mutableStateOf(phone.isPaired) }
    var address by remember { mutableStateOf(phone.origin ?: "") }
    var code by remember { mutableStateOf("") }
    var busy by remember { mutableStateOf(false) }
    var failed by remember { mutableStateOf(false) }
    DisposableEffect(phone) {
        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, _ -> paired = phone.isPaired }
        phone.preferences.registerOnSharedPreferenceChangeListener(listener)
        paired = phone.isPaired
        onDispose { phone.preferences.unregisterOnSharedPreferenceChangeListener(listener) }
    }
    if (paired) {
        Text(stringResource(R.string.phone_connected, phone.origin.orEmpty()))
        Button(onClick = { JournalUpload.schedule(context); RouteUpload.schedule(context); ScreenUpload.schedule(context) }) { Text(stringResource(R.string.sync_now)) }
    } else {
        Text(stringResource(R.string.pair_hint))
        OutlinedTextField(value = address, onValueChange = { address = it }, singleLine = true,
            enabled = phone.origin == null && !busy, label = { Text(stringResource(R.string.server_address)) })
        OutlinedTextField(value = code, onValueChange = { code = it }, singleLine = true,
            enabled = !busy, label = { Text(stringResource(R.string.pair_code)) })
        Button(enabled = !busy && address.isNotBlank() && code.trim().length == 12, onClick = {
            busy = true
            failed = false
            scope.launch {
                try {
                    withContext(Dispatchers.IO) { phone.pair(address, code) }
                    code = ""
                    JournalUpload.schedule(context)
                    RouteUpload.schedule(context)
                    ScreenUpload.schedule(context)
                } catch (e: CancellationException) {
                    throw e
                } catch (_: Exception) {
                    failed = true
                } finally {
                    busy = false
                }
            }
        }) { Text(stringResource(R.string.pair_and_send)) }
        if (failed) Text(stringResource(R.string.pair_failed))
    }
}
