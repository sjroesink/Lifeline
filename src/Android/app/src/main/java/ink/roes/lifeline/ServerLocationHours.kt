package ink.roes.lifeline

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import java.time.Instant
import java.time.format.DateTimeFormatter

@Composable
internal fun ServerLocationHours(report: ServerLocationDay, onDismiss: () -> Unit) {
    val clock = remember(report.zone) { DateTimeFormatter.ofPattern("HH:mm XXX").withZone(report.zone) }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.server_location_hours)) },
        text = {
            Column(
                Modifier.fillMaxWidth().verticalScroll(rememberScrollState()),
                verticalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                Text(stringResource(R.string.server_location_hours_detail))
                for (hour in report.hours) {
                    val from = clock.format(Instant.ofEpochMilli(hour.startMs))
                    val to = clock.format(Instant.ofEpochMilli(hour.endMs))
                    val sources = buildList {
                        if (hour.google) add(R.string.server_location_google)
                        if (hour.phone) add(R.string.server_location_hours_phone)
                        if (hour.manual) add(R.string.server_location_manual_location)
                        if (hour.erased) add(R.string.server_location_calendar_erased)
                        if (isEmpty()) add(R.string.server_location_calendar_empty)
                    }.map { stringResource(it) }
                    HorizontalDivider()
                    Column(verticalArrangement = Arrangement.spacedBy(2.dp)) {
                        Text("$from – $to", style = MaterialTheme.typography.titleSmall)
                        Text(sources.joinToString(" · "))
                    }
                }
            }
        },
        confirmButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.map_done)) } },
    )
}
