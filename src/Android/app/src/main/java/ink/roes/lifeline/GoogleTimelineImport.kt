package ink.roes.lifeline

import android.content.ContentResolver
import android.net.Uri
import android.provider.OpenableColumns
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import java.io.BufferedInputStream
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONObject

internal data class GoogleImportPreview(
    val digest: String,
    val from: LocalDate?,
    val to: LocalDate?,
    val formats: List<String>,
    val counts: Map<String, Long>,
    val coverage: GoogleImportCoverage?,
    val firstImportedDay: LocalDate?,
    val zone: String?,
    val conflictSamples: List<GoogleImportConflict>?,
    val skippedConflicts: Long,
) {
    val importable get() = counts.getValue("importable")
    val conflicts get() = counts.getValue("conflicts")

    companion object {
        fun read(row: JSONObject): GoogleImportPreview {
            val digest = row.getString("digest")
            require(digest.length == 64 && digest.all { it in '0'..'9' || it in 'A'..'F' })
            fun date(field: String) = if (row.isNull(field)) null else LocalDate.parse(row.getString(field))
            val formats = row.getJSONArray("formats")
            return GoogleImportPreview(digest, date("from"), date("to"),
                List(formats.length()) { formats.getString(it) },
                (googleImportCounts.keys + "importable").associateWith { row.getLong(it).also { count -> require(count >= 0) } },
                row.optJSONObject("coverage")?.let(GoogleImportCoverage::read), date("firstImportedDay"),
                row.opt("zone") as? String, row.optJSONArray("conflictSamples")?.let { samples ->
                    List(samples.length()) { GoogleImportConflict.read(samples.getJSONObject(it)) }
                }, row.optLong("skippedConflicts"))
        }
    }
}

internal data class GoogleImportGap(val from: LocalDate, val to: LocalDate)
internal data class GoogleImportYear(val year: Int, val recorded: Int, val importable: Int, val duplicates: Int, val excluded: Int)
internal data class GoogleImportCoverage(
    val recordedDays: Int, val totalDays: Int, val gapCount: Int, val yearCount: Int,
    val gaps: List<GoogleImportGap>, val years: List<GoogleImportYear>,
) {
    companion object {
        fun read(row: JSONObject): GoogleImportCoverage {
            val gaps = row.getJSONArray("gaps")
            val years = row.getJSONArray("years")
            return GoogleImportCoverage(row.getInt("recordedDays"), row.getInt("totalDays"), row.getInt("gapCount"),
                row.getInt("yearCount"), List(gaps.length()) { index ->
                    val gap = gaps.getJSONObject(index)
                    GoogleImportGap(LocalDate.parse(gap.getString("from")), LocalDate.parse(gap.getString("to")))
                }, List(years.length()) { index ->
                    val year = years.getJSONObject(index)
                    GoogleImportYear(year.getInt("year"), year.getInt("recordedDays"), year.getInt("importableDays"),
                        year.getInt("duplicateDays"), year.getInt("excludedDays"))
                })
        }
    }
}

private val googleImportCounts = linkedMapOf(
    "visits" to R.string.google_import_visits,
    "trips" to R.string.google_import_trips,
    "pathPoints" to R.string.google_import_paths,
    "routeGeometries" to R.string.google_import_untimed,
    "positions" to R.string.google_import_positions,
    "duplicates" to R.string.google_import_duplicates,
    "conflicts" to R.string.google_import_conflicts,
    "excluded" to R.string.google_import_excluded,
    "skipped" to R.string.google_import_skipped,
    "ignoredFiles" to R.string.google_import_ignored,
)

private val googleImportFormats = mapOf(
    "android" to R.string.google_import_android,
    "takeout-records" to R.string.google_import_takeout_points,
    "takeout-semantic" to R.string.google_import_takeout_trips,
)

internal suspend fun submitGoogleImport(phone: PhoneConnection, resolver: ContentResolver, uri: Uri, digest: String?,
    skipConflicts: Boolean):
    MobileApi.Reply = withContext(Dispatchers.IO) {
    val origin = phone.origin ?: return@withContext MobileApi.Reply(401, JSONObject())
    val credential = phone.preferences.getString("credential", null)
        ?: return@withContext MobileApi.Reply(401, JSONObject())
    val token = phone.readToken(credential)
    val access = MobileApi.googleImportAccess(origin, token)
    val result = if (access.status != 204) access else {
        val source = resolver.openInputStream(uri) ?: throw java.io.IOException("The document could not be opened.")
        BufferedInputStream(source).use { input ->
            input.mark(2)
            val zip = input.read() == 'P'.code && input.read() == 'K'.code
            input.reset()
            MobileApi.googleImport(origin, token, input, zip, digest, skipConflicts)
        }
    }
    if (phone.preferences.getString("credential", null) != credential)
        return@withContext MobileApi.Reply(401, JSONObject())
    if (result.status == 401) phone.forgetIfCurrent(credential)
    result
}

@Composable
internal fun GoogleTimelineImportDialog(dismiss: () -> Unit, openDay: (LocalDate) -> Unit) {
    val context = LocalContext.current
    val resolver = context.contentResolver
    val phone = remember(context) { PhoneConnection(context.applicationContext) }
    val scope = rememberCoroutineScope()
    var file by rememberSaveable { mutableStateOf<Uri?>(null) }
    var fileName by remember { mutableStateOf<String?>(null) }
    var access by remember { mutableStateOf<ServerLocationState<Unit>>(ServerLocationState.Loading) }
    var refresh by remember { mutableIntStateOf(0) }
    var inventory by remember { mutableStateOf<GoogleImportPreview?>(null) }
    var saved by remember { mutableStateOf(false) }
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableIntStateOf(0) }
    var includeConflicts by remember { mutableStateOf(false) }
    val hasConflictReview = inventory?.conflictSamples != null
    val skipConflicts = hasConflictReview && !includeConflicts
    val importable = (inventory?.importable ?: 0) - if (!saved && skipConflicts) (inventory?.conflicts ?: 0) else 0
    LaunchedEffect(refresh) {
        access = fetchServerLocation(phone, MobileApi::googleImportAccess) { Unit }
    }
    val picker = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { selected ->
        if (selected != null) {
            file = selected
            fileName = null
            inventory = null
            saved = false
            includeConflicts = false
            error = 0
        }
    }
    LaunchedEffect(file) {
        val selected = file ?: return@LaunchedEffect
        fileName = withContext(Dispatchers.IO) {
            runCatching {
                resolver.query(selected, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)
                    ?.use { cursor -> if (cursor.moveToFirst()) cursor.getString(0)?.take(160) else null }
            }.getOrNull()
        }
    }

    fun submit(confirm: Boolean) {
        val selected = file ?: return
        val digest = if (confirm) inventory?.digest ?: return else null
        if (busy || (confirm && importable <= 0)) return
        busy = true
        error = 0
        scope.launch {
            try {
                val response = submitGoogleImport(phone, resolver, selected, digest, skipConflicts)
                when (response.status) {
                    200 -> { inventory = GoogleImportPreview.read(response.body); saved = confirm }
                    401 -> { inventory = null; access = ServerLocationState.Unpaired }
                    403 -> { inventory = null; access = ServerLocationState.Forbidden }
                    412 -> { inventory = null; error = R.string.google_import_changed }
                    400, 415 -> error = R.string.google_import_invalid
                    413 -> error = R.string.google_import_too_large
                    else -> error = R.string.google_import_failed
                }
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: MobileApi.GoogleExportTooLarge) {
                error = R.string.google_import_too_large
            } catch (_: Exception) {
                error = R.string.google_import_failed
            } finally {
                busy = false
            }
        }
    }

    val allowed = access is ServerLocationState.Data
    val report = inventory
    val firstImportedDay = report?.takeIf { saved && it.importable > 0 }?.let { it.firstImportedDay ?: it.from }
    AlertDialog(
        onDismissRequest = { if (!busy) dismiss() },
        title = { Text(stringResource(R.string.google_import_title)) },
        text = {
            Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()),
                verticalArrangement = Arrangement.spacedBy(8.dp)) {
                if (report == null) {
                    Text(stringResource(R.string.google_import_instructions))
                    Text(stringResource(R.string.google_import_privacy))
                }
                if (!allowed) {
                    val message = when (access) {
                        ServerLocationState.Unpaired -> R.string.server_location_unpaired
                        ServerLocationState.Forbidden -> R.string.google_import_forbidden
                        ServerLocationState.Loading -> R.string.server_location_loading
                        ServerLocationState.Unsupported -> R.string.google_import_unsupported
                        else -> R.string.server_location_unavailable
                    }
                    Text(stringResource(message))
                    if (access != ServerLocationState.Loading) TextButton(onClick = {
                        access = ServerLocationState.Loading
                        refresh++
                    }) { Text(stringResource(R.string.server_location_reload)) }
                } else {
                    OutlinedButton(enabled = !busy, onClick = {
                        picker.launch(arrayOf("*/*"))
                    }) { Text(stringResource(R.string.google_import_select)) }
                    if (file != null) Text(fileName ?: stringResource(R.string.google_import_selected))
                }
                if (busy) {
                    LinearProgressIndicator(Modifier.fillMaxWidth())
                    Text(stringResource(R.string.google_import_processing))
                }
                if (report != null) {
                    if (!saved && hasConflictReview && report.conflicts > 0) {
                        GoogleConflictDetails(report)
                        Row(Modifier.fillMaxWidth().toggleable(value = includeConflicts, enabled = !busy, role = Role.Checkbox,
                            onValueChange = { includeConflicts = it }).padding(vertical = 8.dp),
                            horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            Checkbox(checked = includeConflicts, onCheckedChange = null, enabled = !busy)
                            Text(stringResource(R.string.google_include_conflicts))
                        }
                    }
                    GoogleImportCounts(report, saved, importable)
                }
                if (error != 0) Text(stringResource(error), color = MaterialTheme.colorScheme.error)
            }
        },
        confirmButton = {
            when {
                firstImportedDay != null -> Button(onClick = { openDay(firstImportedDay) }) {
                    Text(stringResource(R.string.google_import_open_day))
                }
                report != null && !saved -> Button(enabled = allowed && !busy && importable > 0,
                    onClick = { submit(true) }) { Text(stringResource(R.string.google_import_confirm)) }
                !saved && allowed -> Button(enabled = file != null && !busy,
                    onClick = { submit(false) }) { Text(stringResource(R.string.google_import_preview)) }
            }
        },
        dismissButton = { TextButton(onClick = dismiss, enabled = !busy) { Text(stringResource(R.string.map_done)) } },
    )
}

@Composable
private fun GoogleImportCounts(report: GoogleImportPreview, saved: Boolean, importable: Long) {
    val date = remember { DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM) }
    Text(stringResource(if (saved) R.string.google_import_saved else R.string.google_import_new, importable))
    if (saved && report.skippedConflicts > 0) Text(stringResource(R.string.google_conflicts_skipped, report.skippedConflicts))
    if (report.from != null && report.to != null) Text(importDateSpan(date, report.from, report.to))
    if (!saved) report.coverage?.let { GoogleCoverageDetails(it, date) }
    val formats = report.formats.mapNotNull(googleImportFormats::get)
    if (formats.isNotEmpty()) {
        val names = mutableListOf<String>()
        for (format in formats) names += stringResource(format)
        Text(names.joinToString(" · "))
    }
    for ((key, label) in googleImportCounts) {
        val count = report.counts.getValue(key)
        if (count > 0 || key in listOf("visits", "trips", "positions")) Text(stringResource(label, count))
    }
}

@Composable
private fun GoogleCoverageDetails(coverage: GoogleImportCoverage, date: DateTimeFormatter) {
    var expanded by remember(coverage) { mutableStateOf(false) }
    OutlinedButton(onClick = { expanded = !expanded }) {
        Text(stringResource(R.string.google_coverage_summary, coverage.recordedDays, coverage.totalDays))
    }
    if (!expanded) return
    Text(stringResource(R.string.google_coverage_explanation), style = MaterialTheme.typography.bodySmall)
    if (coverage.years.isNotEmpty()) Text(stringResource(R.string.google_coverage_years),
        style = MaterialTheme.typography.titleSmall)
    for (year in coverage.years) {
        Text(stringResource(R.string.google_coverage_year, year.year.toString(), year.recorded, year.importable,
            year.duplicates, year.excluded))
    }
    if (coverage.years.size < coverage.yearCount)
        Text(stringResource(R.string.google_coverage_latest_years, coverage.years.size))
    if (coverage.gaps.isNotEmpty()) {
        Text(stringResource(R.string.google_coverage_gap_count, coverage.gapCount), style = MaterialTheme.typography.titleSmall)
        for (gap in coverage.gaps) Text(importDateSpan(date, gap.from, gap.to))
        if (coverage.gaps.size < coverage.gapCount)
            Text(stringResource(R.string.google_coverage_largest_gaps, coverage.gaps.size))
    }
}

private fun importDateSpan(date: DateTimeFormatter, from: LocalDate, to: LocalDate): String =
    if (from == to) date.format(from) else "${date.format(from)} – ${date.format(to)}"
