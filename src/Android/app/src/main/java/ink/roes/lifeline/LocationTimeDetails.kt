package ink.roes.lifeline

import androidx.compose.runtime.Composable
import androidx.compose.ui.res.stringResource
import java.time.Instant
import java.time.ZoneId
import java.time.ZoneOffset
import java.time.format.DateTimeFormatter
import java.util.Locale

@Composable
internal fun locationTimeDetails(item: HistoryItem, zone: ZoneId): List<String> {
    val details = mutableListOf<String>()
    locationDurationText(item)?.let(details::add)
    if (item.kind == HistoryKind.MANUAL_TRIP) {
        val mode = locationModeOptions[item.category]
        if (mode != null) details += stringResource(mode)
        details += stringResource(R.string.server_location_manual_trip_endpoints)
    }
    val times = item.sourceTimes(zone)
    if (times != null) {
        val label = if (item.kind == HistoryKind.VISIT || item.kind == HistoryKind.TRIP)
            R.string.server_location_google_source_times else R.string.server_location_phone_source_times
        details += stringResource(label, times)
    }
    return details
}

@Composable
internal fun locationDurationText(item: HistoryItem): String? {
    val durationLabel = when (item.kind) {
        HistoryKind.MANUAL_VISIT, HistoryKind.VISIT -> R.string.server_location_stay_duration
        HistoryKind.PHONE_STOP -> if (item.visitName?.arrivalMs == null) R.string.server_location_observed_window
            else R.string.server_location_stay_duration
        HistoryKind.TRIP, HistoryKind.MANUAL_TRIP -> R.string.server_location_trip_duration
        HistoryKind.PHONE_TRIP -> R.string.server_location_track_duration
        else -> null
    }
    val durationMs = item.displayEnd - item.displayStart
    return when {
        item.kind == HistoryKind.MANUAL_VISIT && durationMs == 0L -> stringResource(R.string.server_location_departure_unknown)
        durationLabel != null && durationMs >= 0 -> stringResource(durationLabel, locationElapsed(durationMs))
        else -> null
    }
}

@Composable
internal fun locationElapsed(ms: Long): String {
    val seconds = ms / 1_000
    if (ms > 0 && seconds == 0L) return stringResource(R.string.server_location_subsecond)
    if (seconds < 60) return stringResource(R.string.duration_seconds, seconds)
    val minutes = seconds / 60
    val hours = minutes / 60
    val minuteLabel = stringResource(R.string.duration_minutes, minutes % 60)
    if (hours == 0L) return minuteLabel
    val hourLabel = stringResource(R.string.server_location_duration_hours, hours)
    return if (minutes % 60 == 0L) hourLabel else "$hourLabel $minuteLabel"
}

internal fun HistoryItem.sourceTimes(zone: ZoneId, locale: Locale = Locale.getDefault()): String? {
    val offsets = sourceOffsets ?: return null
    val start = Instant.ofEpochMilli(startMs)
    val end = Instant.ofEpochMilli(endMs)
    val initial = ZoneOffset.ofTotalSeconds(offsets.start * 60)
    val final = ZoneOffset.ofTotalSeconds(offsets.end * 60)
    if (zone.rules.getOffset(start) == initial && zone.rules.getOffset(end) == final) return null

    val clock = DateTimeFormatter.ofPattern("d MMM uuuu, HH:mm", locale)
    fun format(instant: Instant, offset: ZoneOffset, format: DateTimeFormatter) =
        "${format.format(instant.atOffset(offset))} UTC${offset.id.takeUnless { it == "Z" }.orEmpty()}"
    val first = format(start, initial, clock)
    val last = format(end, final, clock)
    if (start == end && initial == final) return first
    if (first != last) return "$first – $last"

    val seconds = DateTimeFormatter.ofPattern("d MMM uuuu, HH:mm:ss", locale)
    return "${format(start, initial, seconds)} – ${format(end, final, seconds)}"
}
