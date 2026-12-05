package ink.roes.lifeline

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import java.time.ZoneId
import org.json.JSONObject

internal data class GoogleImportVariant(
    val stored: Boolean, val placeName: String?, val category: String?,
    val startPin: HistoryCoordinate?, val endPin: HistoryCoordinate?, val distanceMeters: Double?, val routePoints: Int?,
) {
    companion object {
        fun read(row: JSONObject): GoogleImportVariant {
            fun pin(latitude: String, longitude: String): HistoryCoordinate? {
                val lat = row.optDouble(latitude).takeIf(Double::isFinite) ?: return null
                val lon = row.optDouble(longitude).takeIf(Double::isFinite) ?: return null
                return HistoryCoordinate(lat, lon)
            }
            return GoogleImportVariant(row.getBoolean("stored"), row.opt("placeName") as? String, row.opt("category") as? String,
                pin("latitude", "longitude"), pin("endLatitude", "endLongitude"),
                row.optDouble("distanceMeters").takeIf(Double::isFinite),
                row.optInt("routePoints", -1).takeIf { it >= 0 })
        }
    }
}

internal data class GoogleImportConflict(
    val kind: String, val startMs: Long, val endMs: Long,
    val incoming: GoogleImportVariant, val alternatives: List<GoogleImportVariant>, val moreAlternatives: Boolean,
) {
    companion object {
        fun read(row: JSONObject): GoogleImportConflict {
            val alternatives = row.getJSONArray("alternatives")
            return GoogleImportConflict(row.getString("kind"), row.getLong("startMs"), row.getLong("endMs"),
                GoogleImportVariant.read(row.getJSONObject("incoming")),
                List(alternatives.length()) { GoogleImportVariant.read(alternatives.getJSONObject(it)) },
                row.getBoolean("moreAlternatives"))
        }
    }
}

@Composable
internal fun GoogleConflictDetails(report: GoogleImportPreview) {
    val samples = report.conflictSamples.orEmpty()
    if (samples.isEmpty()) return
    var expanded by remember(report) { mutableStateOf(false) }
    OutlinedButton(onClick = { expanded = !expanded }) { Text(stringResource(R.string.google_review_conflicts)) }
    if (!expanded) return
    val zone = remember(report.zone) { report.zone?.let { ZoneId.of(it) } ?: ZoneId.systemDefault() }
    AlertDialog(
        onDismissRequest = { expanded = false },
        title = { Text(stringResource(R.string.google_review_conflicts)) },
        text = {
            Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()),
                verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(stringResource(R.string.google_conflict_explanation))
                for (sample in samples) {
                    val visit = sample.kind == "visit"
                    val kind = stringResource(if (visit) R.string.google_conflict_visit else R.string.google_conflict_trip)
                    val range = historyTimes(sample.startMs, sample.endMs, zone)
                    OutlinedCard(Modifier.fillMaxWidth()) {
                        Column(Modifier.padding(10.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                            Text("$kind · $range", style = MaterialTheme.typography.titleSmall)
                            ConflictVariant(sample.incoming, visit, R.string.google_conflict_incoming)
                            for (variant in sample.alternatives)
                                ConflictVariant(variant, visit, if (variant.stored) R.string.google_conflict_stored else R.string.google_conflict_in_file)
                            if (sample.moreAlternatives) Text(stringResource(R.string.google_conflict_more))
                        }
                    }
                }
                if (samples.size < report.conflicts)
                    Text(stringResource(R.string.google_conflict_limit, samples.size))
            }
        },
        confirmButton = { TextButton(onClick = { expanded = false }) { Text(stringResource(R.string.map_done)) } },
    )
}

@Composable
private fun ConflictVariant(variant: GoogleImportVariant, visit: Boolean, label: Int) {
    Column {
        Text(stringResource(label), style = MaterialTheme.typography.labelSmall)
        Text(if (visit) variant.placeName ?: stringResource(R.string.server_location_visit)
            else stringResource(googleTravelTitle(variant.category)))
        for ((key, point) in listOf(R.string.google_conflict_start_pin to variant.startPin, R.string.google_conflict_end_pin to variant.endPin)) {
            if (point != null) Text(stringResource(key, point.latitude, point.longitude), style = MaterialTheme.typography.bodySmall)
        }
        variant.distanceMeters?.let { Text(stringResource(R.string.server_location_distance, it / 1000)) }
        variant.routePoints?.let { Text(stringResource(R.string.google_conflict_route_points, it)) }
    }
}
