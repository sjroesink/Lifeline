package ink.roes.lifeline

import android.content.ContentResolver
import android.net.Uri
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.LinearProgressIndicator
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
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

private val createGeoJsonDocument = CreateLocalDocument("application/geo+json")

@Composable
internal fun ServerGeoJsonDialog(day: LocalDate, dismiss: () -> Unit) {
    val context = LocalContext.current.applicationContext
    val resolver = context.contentResolver
    val phone = remember(context) { PhoneConnection(context) }
    val scope = rememberCoroutineScope()
    var pending by rememberSaveable { mutableStateOf<Long?>(null) }
    var busy by remember { mutableStateOf(false) }
    var notice by rememberSaveable { mutableIntStateOf(0) }
    val picker = rememberLauncherForActivityResult(createGeoJsonDocument) { uri ->
        val requested = pending
        pending = null
        if (uri != null && requested != null) {
            busy = true
            scope.launch {
                try { notice = exportServerDay(phone, resolver, uri, LocalDate.ofEpochDay(requested)) }
                finally { busy = false }
            }
        }
    }
    val idle = pending == null && !busy
    AlertDialog(
        onDismissRequest = { if (idle) dismiss() },
        title = { Text(stringResource(R.string.server_location_export_geojson)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(stringResource(R.string.server_location_export_help, day.toString()))
                if (busy) LinearProgressIndicator(Modifier.fillMaxWidth())
                if (notice != 0) Text(stringResource(notice))
            }
        },
        confirmButton = {
            Button(enabled = idle, onClick = {
                if (busy || pending != null) return@Button
                notice = 0
                pending = day.toEpochDay()
                try { picker.launch("lifeline-locations-$day.geojson") }
                catch (_: android.content.ActivityNotFoundException) {
                    pending = null
                    notice = R.string.server_location_export_failed
                }
            }) { Text(stringResource(R.string.route_export_choose_file)) }
        },
        dismissButton = { TextButton(enabled = idle, onClick = dismiss) { Text(stringResource(R.string.map_done)) } },
    )
}

private suspend fun exportServerDay(phone: PhoneConnection, resolver: ContentResolver, uri: Uri, day: LocalDate): Int =
    withContext(Dispatchers.IO) {
        fun fail(message: Int): Int {
            removeCreatedFile(resolver, uri)
            return message
        }
        try {
            val report = when (val state = loadServerLocationDay(phone, day)) {
                is ServerLocationState.Data -> state.report
                ServerLocationState.Forbidden -> return@withContext fail(R.string.server_location_forbidden)
                ServerLocationState.Unpaired -> return@withContext fail(R.string.server_location_unpaired)
                ServerLocationState.Unsupported -> return@withContext fail(R.string.server_location_unsupported)
                else -> return@withContext fail(R.string.server_location_unavailable)
            }
            val result = serverDayGeoJson(day, report)
            if (result.getJSONArray("features").length() == 0)
                return@withContext fail(R.string.server_location_empty)
            val output = resolver.openOutputStream(uri, "w") ?: throw IOException("Could not open the GeoJSON document.")
            output.bufferedWriter(Charsets.UTF_8).use { it.write(result.toString()) }
            if (report.truncated) R.string.server_location_export_truncated else R.string.server_location_export_saved
        } catch (cancelled: CancellationException) {
            withContext(NonCancellable) { removeCreatedFile(resolver, uri) }
            throw cancelled
        } catch (_: Exception) {
            fail(R.string.server_location_export_failed)
        }
    }
