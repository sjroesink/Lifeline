package ink.roes.lifeline

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.launch

@Composable
internal fun ServerGoogleRecordErase(phone: PhoneConnection, id: String, revision: String, title: String,
    onDismiss: () -> Unit, onErased: () -> Unit, onRefresh: () -> Unit) {
    val scope = rememberCoroutineScope()
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableIntStateOf(0) }
    val stale = error == R.string.server_location_google_erase_stale
    AlertDialog(
        onDismissRequest = { if (!busy) onDismiss() },
        title = { Text(stringResource(R.string.server_location_erase_google_record)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(stringResource(R.string.server_location_confirm_erase_google_record, title))
                Text(stringResource(R.string.server_location_erase_google_record_effect))
                if (error != 0) Text(stringResource(error), color = MaterialTheme.colorScheme.error)
            }
        },
        confirmButton = {
            if (stale) TextButton(onClick = onRefresh) { Text(stringResource(R.string.server_location_reload)) }
            else Button(enabled = !busy, onClick = {
                busy = true
                error = 0
                scope.launch {
                    when (eraseServerGoogleRecord(phone, id, revision)) {
                        is ServerLocationState.Data -> onErased()
                        ServerLocationState.Conflict, ServerLocationState.Unsupported -> error = R.string.server_location_google_erase_stale
                        ServerLocationState.Forbidden -> error = R.string.server_location_google_erase_forbidden
                        else -> error = R.string.server_location_google_erase_failed
                    }
                    busy = false
                }
            }) { Text(stringResource(R.string.server_location_google_erase_confirm)) }
        },
        dismissButton = { TextButton(enabled = !busy, onClick = onDismiss) { Text(stringResource(R.string.cancel)) } },
    )
}
