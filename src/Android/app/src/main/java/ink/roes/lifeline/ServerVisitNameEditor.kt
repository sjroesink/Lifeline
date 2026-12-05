package ink.roes.lifeline

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import java.time.LocalDate
import kotlinx.coroutines.launch

@Composable
internal fun ServerVisitNameEditor(phone: PhoneConnection, day: LocalDate, item: HistoryItem,
    onDismiss: () -> Unit, onSaved: (String) -> Unit) {
    val id = item.visitId ?: return
    val scope = rememberCoroutineScope()
    var name by remember { mutableStateOf(item.name.orEmpty()) }
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableIntStateOf(0) }

    fun save(label: String?) {
        if (busy) return
        busy = true
        error = 0
        scope.launch {
            when (val result = saveServerVisitName(phone, day, id, label, item.visitName?.revision)) {
                is ServerLocationState.Data -> onSaved(result.report.id)
                ServerLocationState.Conflict, ServerLocationState.Unsupported -> error = R.string.server_location_name_stale
                ServerLocationState.Forbidden -> error = R.string.server_location_name_forbidden
                else -> error = R.string.server_location_name_failed
            }
            busy = false
        }
    }

    AlertDialog(
        onDismissRequest = { if (!busy) onDismiss() },
        title = { Text(stringResource(R.string.server_location_name_visit)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedTextField(value = name, onValueChange = { name = it.take(160) }, singleLine = true,
                    enabled = !busy, modifier = Modifier.fillMaxWidth(),
                    label = { Text(stringResource(R.string.server_location_search_name)) })
                if (item.visitName?.name != null) TextButton(onClick = { save(null) }, enabled = !busy) {
                    Text(stringResource(R.string.server_location_name_reset))
                }
                if (error != 0) Text(stringResource(error), color = MaterialTheme.colorScheme.error)
            }
        },
        confirmButton = {
            Button(onClick = { save(name.trim()) }, enabled = name.isNotBlank() && !busy) {
                Text(stringResource(R.string.server_location_name_save))
            }
        },
        dismissButton = { TextButton(onClick = onDismiss, enabled = !busy) { Text(stringResource(R.string.cancel)) } },
    )
}
