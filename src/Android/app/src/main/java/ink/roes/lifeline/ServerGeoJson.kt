package ink.roes.lifeline

import java.io.Writer
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import kotlin.math.abs
import org.json.JSONArray
import org.json.JSONObject

internal fun serverDayGeoJson(day: LocalDate, report: ServerLocationDay): JSONObject {
    val features = report.exportableItems().map(::feature).toList()
    return JSONObject().put("type", "FeatureCollection").put("day", day.toString())
        .put("timeZone", report.zone.id).put("truncated", report.truncated).put("features", JSONArray(features))
}

private fun ServerLocationDay.exportableItems() = (intervals + positions).asSequence()
    .filter { it.kind != HistoryKind.SIMULATION }
    .sortedWith(compareBy(HistoryItem::displayStart, HistoryItem::id))

internal class ServerPeriodGeoJson(private val output: Writer, private val from: LocalDate, private val to: LocalDate) {
    private data class SharedFeature(val json: JSONObject, val endMs: Long, val days: JSONArray = JSONArray())

    private val shared = mutableMapOf<String, SharedFeature>()
    private val truncatedDays = JSONArray()
    private var zone: ZoneId? = null
    private var next = from
    private var hasFeatures = false

    fun day(day: LocalDate, report: ServerLocationDay) {
        require(day == next && day <= to)
        if (zone == null) {
            zone = report.zone
            val header = JSONObject().put("type", "FeatureCollection").put("from", from.toString())
                .put("to", to.toString()).put("timeZone", report.zone.id)
            output.write(header.toString().dropLast(1) + ",\"features\":[")
        }
        require(zone == report.zone)
        if (report.truncated) truncatedDays.put(day.toString())
        next = day.plusDays(1)
        val nextStart = next.atStartOfDay(report.zone).toInstant().toEpochMilli()
        for (item in report.exportableItems()) {
            if (item.kind in wholeRecords && (item.id in shared || (item.displayEnd >= nextStart && day < to))) {
                shared.getOrPut(item.id) { SharedFeature(feature(item), item.displayEnd) }.days.put(day.toString())
            } else {
                writeFeature(feature(item), JSONArray().put(day.toString()))
            }
        }
        // Only whole records that can appear again need to survive across day boundaries.
        val remaining = shared.values.iterator()
        while (remaining.hasNext()) {
            val record = remaining.next()
            if (day == to || record.endMs < nextStart) {
                writeFeature(record.json, record.days)
                remaining.remove()
            }
        }
    }

    fun finish(): Int {
        check(next == to.plusDays(1))
        output.write("],\"truncated\":${truncatedDays.length() > 0},\"truncatedDays\":$truncatedDays}")
        return when {
            !hasFeatures -> R.string.server_location_export_period_empty
            truncatedDays.length() > 0 -> R.string.server_location_export_period_truncated
            else -> R.string.server_location_export_saved
        }
    }

    private fun writeFeature(json: JSONObject, calendarDays: JSONArray) {
        if (hasFeatures) output.write(",")
        json.getJSONObject("properties").put("calendarDays", calendarDays)
        output.write(json.toString())
        hasFeatures = true
    }

    private companion object {
        val wholeRecords = setOf(HistoryKind.VISIT, HistoryKind.TRIP, HistoryKind.MANUAL_VISIT,
            HistoryKind.MANUAL_TRIP, HistoryKind.POSITION)
    }
}

private fun feature(item: HistoryItem): JSONObject {
    val (kind, origin) = when (item.kind) {
        HistoryKind.MANUAL_VISIT -> "manual-visit" to "manual"
        HistoryKind.MANUAL_TRIP -> "manual-trip" to "manual"
        HistoryKind.VISIT -> "visit" to "google"
        HistoryKind.TRIP -> "google-trip" to "google"
        HistoryKind.GOOGLE_PATH -> "google-path" to "google"
        HistoryKind.POSITION -> "fix" to "google"
        HistoryKind.PHONE -> "phone" to if (item.importedGpx) "gpx" else "phone"
        HistoryKind.SIMULATION -> error("Simulated positions are not exportable.")
        HistoryKind.PHONE_STOP -> "phone-stop" to "phone-estimate"
        HistoryKind.PHONE_TRIP -> "phone-trip" to "phone-estimate"
        HistoryKind.PHONE_GAP -> "phone-gap" to "phone-estimate"
    }
    val sourceMode = when (item.kind) {
        HistoryKind.TRIP -> item.category
        HistoryKind.PHONE_TRIP -> item.travelEstimate?.mode
        else -> null
    }
    val properties = JSONObject().put("kind", kind).put("origin", origin)
        .put("name", item.visitName?.name ?: item.reusedName ?: item.name)
        .put("start", timestamp(item.displayStart))
        .put("end", timestamp(item.displayEnd.takeUnless { item.kind == HistoryKind.MANUAL_VISIT && it == item.displayStart }))
        .put("recordedAt", item.recordedAt)
        .put("arrivalAfter", timestamp(item.arrivalAfterMs)).put("departureBefore", timestamp(item.departureBeforeMs))
        .put("distanceMeters", item.distanceMeters).put("travelMode", item.tripMode?.mode ?: item.category ?: sourceMode)
        .put("sourceTravelMode", sourceMode)
    if (item.visitId != null || item.tripId != null) {
        properties.put("sourceStart", timestamp(item.startMs)).put("sourceEnd", timestamp(item.endMs))
    }
    item.sourceOffsets?.let {
        properties.put("sourceOffsetMinutes", JSONObject().put("start", it.start).put("end", it.end))
    }
    if (item.visitName?.position != null) properties.put("positionCorrected", true)
    if (item.untimed) properties.put("untimedRouteGeometry", true)
    item.observations?.let { points ->
        properties.put("observations", JSONArray(points.map { observation ->
            JSONObject().put("time", timestamp(observation.at)).put("coordinates", observation.point.position())
                .put("gapBefore", observation.gap)
        }))
    }
    return JSONObject().put("type", "Feature").put("geometry", geometry(item.displayPaths) ?: JSONObject.NULL)
        .put("properties", properties)
}

private fun geometry(paths: List<List<HistoryCoordinate>>): JSONObject? {
    val (lines, points) = paths.flatMap(::splitAntimeridian).partition { it.size > 1 }
    val line = when (lines.size) {
        0 -> null
        1 -> coordinates("LineString", JSONArray(lines.single().map(HistoryCoordinate::position)))
        else -> coordinates("MultiLineString", JSONArray(lines.map { JSONArray(it.map(HistoryCoordinate::position)) }))
    }
    val point = when (points.size) {
        0 -> null
        1 -> coordinates("Point", points.single().single().position())
        else -> coordinates("MultiPoint", JSONArray(points.map { it.single().position() }))
    }
    return if (line != null && point != null)
        JSONObject().put("type", "GeometryCollection").put("geometries", JSONArray(listOf(line, point)))
    else line ?: point
}

private fun splitAntimeridian(path: List<HistoryCoordinate>): List<List<HistoryCoordinate>> {
    if (path.isEmpty()) return emptyList()
    var segment = mutableListOf(path.first())
    val parts = mutableListOf<List<HistoryCoordinate>>(segment)
    for (index in 1 until path.size) {
        val previous = path[index - 1]
        val point = path[index]
        if (abs(point.longitude - previous.longitude) <= 180) {
            segment.add(point)
            continue
        }
        val edge = if (previous.longitude > 0) 180.0 else -180.0
        val width = point.longitude + 2 * edge - previous.longitude
        val latitude = if (width == 0.0) previous.latitude
            else previous.latitude + (point.latitude - previous.latitude) * (edge - previous.longitude) / width
        val border = HistoryCoordinate(latitude, edge)
        if (segment.last() != border) segment.add(border)
        segment = mutableListOf(HistoryCoordinate(latitude, -edge))
        if (segment.last() != point) segment.add(point)
        parts.add(segment)
    }
    return parts
}

private fun HistoryCoordinate.position() = JSONArray().put(longitude).put(latitude)
private fun coordinates(type: String, positions: JSONArray) = JSONObject().put("type", type).put("coordinates", positions)
private fun timestamp(ms: Long?) = ms?.let { Instant.ofEpochMilli(it).toString() }
