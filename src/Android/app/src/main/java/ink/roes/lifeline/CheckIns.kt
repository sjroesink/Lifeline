package ink.roes.lifeline

import java.time.Instant
import java.time.DateTimeException
import java.time.LocalDateTime
import java.time.ZoneId
import java.time.format.DateTimeParseException
import kotlinx.serialization.json.Json
import org.json.JSONObject

// An explicit open episode is distinct from an older observation without a recorded end.
internal const val OPEN_EPISODE = Long.MAX_VALUE

internal fun episodeUntil(values: JSONObject, zone: String, trackOpen: Boolean): Long? {
    val text = if (values.isNull("end")) "" else values.optString("end")
    if (text.isBlank()) return if (trackOpen) OPEN_EPISODE else null
    return try { Instant.parse(text).toEpochMilli() }
    catch (_: DateTimeParseException) {
        try { LocalDateTime.parse(text).atZone(ZoneId.of(zone)).withLaterOffsetAtOverlap().toInstant().toEpochMilli() }
        catch (_: DateTimeException) { null } // Preserve legacy free-form end values without inferring a duration.
    }
}

internal fun newCheckIn(type: FavoriteType, value: String, start: Instant, end: Instant?, zone: ZoneId): PendingEntry {
    require(type.key in listOf("energy", "mood", "headache"))
    require(end == null || (type.fields.any { it.key == "end" && it.kind == "time" } && end > start))
    val key = if (type.key == "headache") "severity" else "score"
    val values = requireNotNull(type.values(mapOf(key to value)))
    if (end != null) values.put("end", end.toString())
    return PendingEntry.create(type.key, type.version, values.toString()).copy(
        observedAt = start.toString(), zone = zone.id, schemaJson = Json.encodeToString(type),
        episodeUntilMs = end?.toEpochMilli() ?: OPEN_EPISODE.takeIf { type.key == "headache" })
}
