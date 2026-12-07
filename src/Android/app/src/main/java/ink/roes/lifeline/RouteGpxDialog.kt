package ink.roes.lifeline

import android.content.ContentResolver
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.provider.DocumentsContract
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import java.io.IOException
import java.time.LocalDate
import java.time.ZoneId
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

private val createGpxDocument = object : ActivityResultContracts.CreateDocument("application/gpx+xml") {
    override fun createIntent(context: Context, input: String): Intent =
        super.createIntent(context, input).putExtra(Intent.EXTRA_LOCAL_ONLY, true)
}

@Composable
internal fun RouteGpxDialog(history: RouteHistory, day: LocalDate, zone: ZoneId, dismiss: () -> Unit) {
    val resolver = LocalContext.current.contentResolver
    val scope = rememberCoroutineScope()
    var fromEpoch by rememberSaveable { mutableStateOf<Long?>(null) }
    var toEpoch by rememberSaveable { mutableStateOf<Long?>(null) }
    var pending by rememberSaveable { mutableStateOf<LongArray?>(null) }
    var busy by remember { mutableStateOf(false) }
    var notice by rememberSaveable { mutableIntStateOf(0) }
    val selectedFrom = fromEpoch?.let(LocalDate::ofEpochDay)
    val selectedTo = toEpoch?.let(LocalDate::ofEpochDay)
    val from = selectedFrom ?: day
    val to = selectedTo ?: day
    val valid = from.year >= 1970 && to.year <= 9998 && to.toEpochDay() - from.toEpochDay() in 0L..30L

    val picker = rememberLauncherForActivityResult(createGpxDocument) { uri ->
        val range = pending
        pending = null
        if (uri != null && range != null) {
            busy = true
            scope.launch {
                try { notice = exportGpx(history, resolver, uri, range[0], range[1]) }
                finally { busy = false }
            }
        }
    }
    val idle = pending == null && !busy
    AlertDialog(
        onDismissRequest = { if (idle) dismiss() },
        title = { Text(stringResource(R.string.route_export_gpx)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(stringResource(R.string.route_export_help))
                LocationSearchDates(day, selectedFrom, selectedTo, enabled = idle) { first, last ->
                    fromEpoch = first?.toEpochDay()
                    toEpoch = last?.toEpochDay()
                    notice = 0
                }
                if (!valid) Text(stringResource(R.string.server_location_place_summary_dates), color = MaterialTheme.colorScheme.error)
                if (busy) LinearProgressIndicator(Modifier.fillMaxWidth())
                if (notice != 0) Text(stringResource(notice))
            }
        },
        confirmButton = {
            Button(enabled = valid && idle, onClick = {
                if (busy || pending != null) return@Button
                notice = 0
                busy = true
                scope.launch {
                    val start = from.atStartOfDay(zone).toInstant().toEpochMilli()
                    val end = to.plusDays(1).atStartOfDay(zone).toInstant().toEpochMilli()
                    try {
                        if (history.recordedDayPoints(start, end).points == 0) notice = R.string.route_export_empty
                        else {
                            pending = longArrayOf(start, end)
                            val name = if (from == to) "lifeline-route-$from.gpx" else "lifeline-route-$from--$to.gpx"
                            picker.launch(name)
                        }
                    } catch (cancelled: CancellationException) {
                        throw cancelled
                    } catch (_: Exception) {
                        pending = null
                        notice = R.string.route_export_failed
                    } finally { busy = false }
                }
            }) { Text(stringResource(R.string.route_export_choose_file)) }
        },
        dismissButton = { TextButton(enabled = idle, onClick = dismiss) { Text(stringResource(R.string.map_done)) } },
    )
}

private suspend fun exportGpx(history: RouteHistory, resolver: ContentResolver, uri: Uri, start: Long, end: Long): Int =
    withContext(Dispatchers.IO) {
        try {
            val fixes = history.exportFixes(start, end)
            if (fixes.isEmpty()) {
                removeCreatedFile(resolver, uri)
                return@withContext R.string.route_export_empty
            }
            val output = resolver.openOutputStream(uri, "w") ?: throw IOException("Could not open the GPX document.")
            output.buffered().use { writeRouteGpx(fixes, it) }
            R.string.route_export_saved
        } catch (cancelled: CancellationException) {
            withContext(NonCancellable) { removeCreatedFile(resolver, uri) }
            throw cancelled
        } catch (_: Exception) {
            removeCreatedFile(resolver, uri)
            R.string.route_export_failed
        }
    }

private fun removeCreatedFile(resolver: ContentResolver, uri: Uri) {
    runCatching { DocumentsContract.deleteDocument(resolver, uri) }
}
