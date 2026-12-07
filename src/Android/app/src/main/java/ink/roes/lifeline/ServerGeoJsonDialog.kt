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
    val picker = rememberLauncherForActivityResult(createGeoJsonDocument) { uri ->
        val requested = pending
        pending = null
        if (uri != null && requested != null) {
            busy = true
            scope.launch {
                try {
                    notice = exportServerLocations(phone, resolver, uri,
                        LocalDate.ofEpochDay(requested[0]), LocalDate.ofEpochDay(requested[1]))
                }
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
                LocationSearchDates(day, selectedFrom, selectedTo, enabled = idle) { first, last ->
                    fromEpoch = first?.toEpochDay()
                    toEpoch = last?.toEpochDay()
                    notice = 0
                }
                if (!valid) Text(stringResource(R.string.server_location_place_summary_dates),
                    color = MaterialTheme.colorScheme.error)
                if (busy) LinearProgressIndicator(Modifier.fillMaxWidth())
                if (notice != 0) Text(stringResource(notice))
            }
        },
        confirmButton = {
            Button(enabled = valid && idle, onClick = {
                if (busy || pending != null) return@Button
                notice = 0
                pending = longArrayOf(from.toEpochDay(), to.toEpochDay())
                val name = if (from == to) "lifeline-locations-$from.geojson" else "lifeline-locations-$from--$to.geojson"
                try { picker.launch(name) }
                catch (_: android.content.ActivityNotFoundException) {
                    pending = null
                    notice = R.string.server_location_export_failed
                }
            }) { Text(stringResource(R.string.route_export_choose_file)) }
        },
        dismissButton = { TextButton(enabled = idle, onClick = dismiss) { Text(stringResource(R.string.map_done)) } },
    )
}

private suspend fun exportServerLocations(phone: PhoneConnection, resolver: ContentResolver, uri: Uri,
    from: LocalDate, to: LocalDate): Int =
    withContext(Dispatchers.IO) {
        fun fail(message: Int): Int {
            removeCreatedFile(resolver, uri)
            return message
        }
        try {
            val notice = if (from == to) saveServerDay(phone, resolver, uri, from)
                else saveServerPeriod(phone, resolver, uri, from, to)
            if (notice in savedNotices) notice else fail(notice)
        } catch (cancelled: CancellationException) {
            withContext(NonCancellable) { removeCreatedFile(resolver, uri) }
            throw cancelled
        } catch (_: Exception) {
            fail(R.string.server_location_export_failed)
        }
    }

private val savedNotices = setOf(R.string.server_location_export_saved, R.string.server_location_export_truncated,
    R.string.server_location_export_period_truncated)

private suspend fun saveServerDay(phone: PhoneConnection, resolver: ContentResolver, uri: Uri, day: LocalDate): Int =
    when (val state = loadServerLocationDay(phone, day)) {
        is ServerLocationState.Data -> {
            val result = serverDayGeoJson(day, state.report)
            if (result.getJSONArray("features").length() == 0) R.string.server_location_empty
            else {
                resolver.geoJsonWriter(uri).use { it.write(result.toString()) }
                if (state.report.truncated) R.string.server_location_export_truncated else R.string.server_location_export_saved
            }
        }
        else -> state.exportNotice()
    }

private suspend fun saveServerPeriod(phone: PhoneConnection, resolver: ContentResolver, uri: Uri,
    from: LocalDate, to: LocalDate): Int =
    resolver.geoJsonWriter(uri).use { output ->
        val export = ServerPeriodGeoJson(output, from, to)
        when (val state = loadServerLocationPeriod(phone, from, to, export::day)) {
            is ServerLocationState.Data -> export.finish()
            else -> state.exportNotice()
        }
    }

private fun ContentResolver.geoJsonWriter(uri: Uri) =
    (openOutputStream(uri, "w") ?: throw IOException("Could not open the GeoJSON document.")).bufferedWriter(Charsets.UTF_8)

private fun ServerLocationState<*>.exportNotice(): Int = when (this) {
    ServerLocationState.Forbidden -> R.string.server_location_forbidden
    ServerLocationState.Unpaired -> R.string.server_location_unpaired
    ServerLocationState.Unsupported -> R.string.server_location_unsupported
    else -> R.string.server_location_unavailable
}
