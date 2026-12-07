package ink.roes.lifeline

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Checkbox
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import java.time.LocalDate
import kotlinx.coroutines.launch

@Composable
internal fun ServerVisitNameEditor(phone: PhoneConnection, day: LocalDate, item: HistoryItem, allowReuse: Boolean,
    allowRadius: Boolean,
    onDismiss: () -> Unit, onSaved: (String) -> Unit) {
    val id = item.visitId ?: return
    val scope = rememberCoroutineScope()
    var name by remember { mutableStateOf((item.reusedName ?: item.name).orEmpty()) }
    var reuseName by remember { mutableStateOf(item.visitName?.reuseName == true) }
    var radius by remember { mutableStateOf((item.visitName?.radiusMeters ?: 100).toString()) }
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableIntStateOf(0) }
    val editRadius = allowRadius && allowReuse && reuseName && item.displayPaths.any { it.isNotEmpty() }
    val meters = radius.toIntOrNull()?.takeIf { it in savedPlaceRadiusRange }

    fun save(label: String?) {
        if (busy || (label != null && editRadius && meters == null)) return
        busy = true
        error = 0
        scope.launch {
            when (val result = saveServerVisitName(phone, day, id, label, item.visitName?.revision,
                if (allowReuse) label != null && reuseName else null,
                meters.takeIf { label != null && editRadius })) {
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
                if (allowReuse && (item.hasKnownPlaceId || item.displayPaths.isNotEmpty())) {
                    Row(Modifier.fillMaxWidth().toggleable(reuseName, enabled = !busy, role = Role.Checkbox,
                        onValueChange = { reuseName = it }), verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        Checkbox(checked = reuseName, onCheckedChange = null, enabled = !busy)
                        Text(stringResource(R.string.server_location_reuse_visit_name))
                    }
                }
                if (editRadius) OutlinedTextField(
                    value = radius, onValueChange = { radius = it }, singleLine = true,
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                    enabled = !busy, modifier = Modifier.fillMaxWidth(), isError = meters == null,
                    label = { Text(stringResource(R.string.server_location_saved_place_radius_input)) },
                    supportingText = if (meters == null) {
                        { Text(stringResource(R.string.server_location_saved_place_radius_range)) }
                    } else null,
                )
                if (item.visitName?.name != null) TextButton(onClick = { save(null) }, enabled = !busy) {
                    Text(stringResource(R.string.server_location_name_reset))
                }
                if (error != 0) Text(stringResource(error), color = MaterialTheme.colorScheme.error)
            }
        },
        confirmButton = {
            Button(onClick = { save(name.trim()) }, enabled = name.isNotBlank() && !busy && (!editRadius || meters != null)) {
                Text(stringResource(R.string.server_location_name_save))
            }
        },
        dismissButton = { TextButton(onClick = onDismiss, enabled = !busy) { Text(stringResource(R.string.cancel)) } },
    )
}
