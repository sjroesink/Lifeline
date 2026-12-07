package ink.roes.lifeline

import java.net.SocketException
import java.net.SocketTimeoutException
import java.net.UnknownHostException
import java.time.LocalDate
import java.time.ZoneId
import java.util.UUID
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject

internal data class HistoryCoordinate(val latitude: Double, val longitude: Double)
internal data class HistoryObservation(val at: Long, val point: HistoryCoordinate, val gap: Boolean)
internal val savedPlaceRadiusRange = 25..5000

internal data class VisitNameInfo(val id: String, val name: String?, val revision: String,
    val arrivalMs: Long?, val departureMs: Long?, val position: HistoryCoordinate?, val reuseName: Boolean,
    val radiusMeters: Int? = null) {
    companion object {
        fun read(row: JSONObject) = VisitNameInfo(row.getString("id"),
            if (row.isNull("name")) null else row.getString("name"), row.getString("revision"),
            row.optLong("arrivalMs", -1).takeIf { it >= 0 }, row.optLong("departureMs", -1).takeIf { it >= 0 },
            row.optJSONObject("position")?.let { coordinate ->
                val latitude = coordinate.optDouble("latitude")
                val longitude = coordinate.optDouble("longitude")
                if (latitude in -90.0..90.0 && longitude in -180.0..180.0)
                    HistoryCoordinate(latitude, longitude) else null
            }, row.optBoolean("reuseName"), row.optInt("radiusMeters").takeIf { it in savedPlaceRadiusRange })
    }
}
internal data class TripModeInfo(val id: String, val mode: String?, val revision: String) {
    companion object {
        fun read(row: JSONObject) = TripModeInfo(row.getString("id"),
            if (row.isNull("mode")) null else row.getString("mode"), row.getString("revision"))
    }
}
internal data class TravelEstimateLeg(val startMs: Long, val endMs: Long, val mode: String?)
internal data class TravelEstimateInfo(val mode: String?, val mixed: Boolean, val legs: List<TravelEstimateLeg>, val truncated: Boolean) {
    companion object {
        fun read(row: JSONObject): TravelEstimateInfo {
            val legs = row.getJSONArray("legs")
            return TravelEstimateInfo(row.opt("mode") as? String, row.optBoolean("mixed"), List(legs.length()) { index ->
                val leg = legs.getJSONObject(index)
                TravelEstimateLeg(leg.getLong("startMs"), leg.getLong("endMs"), leg.opt("mode") as? String)
            }, row.optBoolean("truncated"))
        }
    }
}
internal enum class HistoryKind {
    VISIT, TRIP, GOOGLE_PATH, POSITION, PHONE, SIMULATION, PHONE_STOP, PHONE_TRIP, PHONE_GAP, MANUAL_VISIT, MANUAL_TRIP;

    val isVisit get() = this == VISIT || this == PHONE_STOP || this == MANUAL_VISIT
}

internal enum class ManualLocationKind(val path: String, val itemKind: HistoryKind, val prefix: String) {
    VISIT("location-history/manual-visits", HistoryKind.MANUAL_VISIT, "manual-"),
    TRIP("location-history/manual-trips", HistoryKind.MANUAL_TRIP, "manual-trip-");

    fun focus(id: String) = prefix + id.replace("-", "")
}

internal data class ManualLocationVersion(val kind: ManualLocationKind, val id: UUID, val revision: UUID) {
    val focus get() = kind.focus(id.toString())

    companion object {
        fun read(kind: ManualLocationKind, row: JSONObject) = ManualLocationVersion(kind,
            UUID.fromString(row.getString("id")), UUID.fromString(row.getString("revision")),
        )
    }
}

internal data class HistoryItem(
    val id: String,
    val kind: HistoryKind,
    val startMs: Long,
    val endMs: Long,
    val paths: List<List<HistoryCoordinate>>,
    val name: String? = null,
    val category: String? = null,
    val distanceMeters: Double? = null,
    val untimed: Boolean = false,
    val arrivalAfterMs: Long? = null,
    val departureBeforeMs: Long? = null,
    val visitId: String? = null,
    val visitName: VisitNameInfo? = null,
    val tripId: String? = null,
    val tripMode: TripModeInfo? = null,
    val reusedName: String? = null,
    val hasKnownPlaceId: Boolean = false,
    val travelEstimate: TravelEstimateInfo? = null,
    val manualVersion: ManualLocationVersion? = null,
    val sourceOffsets: SourceOffsets? = null,
    val googleRecordId: String? = null,
    val importedGpx: Boolean = false,
    val recordedAt: String? = null,
    val observations: List<HistoryObservation>? = null,
) {
    val displayStart get() = visitName?.arrivalMs ?: startMs
    val displayEnd get() = visitName?.departureMs ?: endMs
    val displayPaths get() = visitName?.position?.let { listOf(listOf(it)) } ?: paths
}

internal data class SourceOffsets(val start: Int, val end: Int)

internal data class LocationHourPresence(
    val startMs: Long,
    val endMs: Long,
    val google: Boolean,
    val phone: Boolean,
    val erased: Boolean,
    val manual: Boolean,
)

internal data class ServerLocationDay(
    val zone: ZoneId,
    val intervals: List<HistoryItem>,
    val positions: List<HistoryItem>,
    val truncated: Boolean,
    val canEditVisitNames: Boolean,
    val canEditLocationCorrections: Boolean,
    val canEditVisitPosition: Boolean,
    val canReuseVisitNames: Boolean,
    val hasLocationCalendar: Boolean,
    val canManageManualVisits: Boolean,
    val canEraseGoogleRecords: Boolean,
    val hasNearbyVisitSearch: Boolean,
    val hasNearbyVisitSearchRadius: Boolean,
    val previousRecordedDay: LocalDate?,
    val nextRecordedDay: LocalDate?,
    val hours: List<LocationHourPresence>,
    val canManageManualTrips: Boolean,
    val hasTripSearch: Boolean,
    val hasSavedPlaces: Boolean,
    val visitMatches: List<VisitMatch> = emptyList(),
    val tripMatches: List<TripMatch> = emptyList(),
    val offlineCopy: OfflineLocationCopy? = null,
    val canSaveOffline: Boolean = false,
    val offlineSaved: Boolean = false,
    val hasSavedPlaceRadius: Boolean = false,
    val canSaveVisitNameWithPosition: Boolean = false,
    val hasSavedPlaceSummary: Boolean = false,
    val hasTravelSummary: Boolean = false,
    val hasVisitMap: Boolean = false,
) {
    fun canManage(kind: ManualLocationKind) = when (kind) {
        ManualLocationKind.VISIT -> canManageManualVisits
        ManualLocationKind.TRIP -> canManageManualTrips
    }

    fun timelineGroups(): List<List<HistoryItem>> {
        val byId = intervals.associateBy { it.id }
        val peers = mutableMapOf<String, HistoryItem>()
        fun pair(googleId: String, phoneId: String, googleKind: HistoryKind, phoneKind: HistoryKind) {
            val google = byId[googleId]?.takeIf { it.kind == googleKind } ?: return
            val phone = byId[phoneId]?.takeIf { it.kind == phoneKind } ?: return
            peers[google.id] = phone
            peers[phone.id] = google
        }
        for (match in visitMatches) pair("visit-${match.googleVisitId}", match.phoneStopId, HistoryKind.VISIT, HistoryKind.PHONE_STOP)
        for (match in tripMatches) pair("trip-${match.googleTripId}", match.phoneTripId, HistoryKind.TRIP, HistoryKind.PHONE_TRIP)
        val included = mutableSetOf<String>()
        return intervals.mapNotNull { item ->
            if (!included.add(item.id)) return@mapNotNull null
            val peer = peers[item.id]
            if (peer != null && included.add(peer.id)) listOf(item, peer) else listOf(item)
        }
    }

    data class VisitMatch(val googleVisitId: String, val phoneStopId: String)
    data class TripMatch(val googleTripId: String, val phoneTripId: String)

    companion object {
        fun read(day: LocalDate, body: JSONObject): ServerLocationDay {
            require(day.toString() == body.getString("day"))
            val zone = ZoneId.of(body.getString("zone"))
            val intervals = mutableListOf<HistoryItem>()
            val positions = mutableListOf<HistoryItem>()
            val tracks = linkedMapOf<String, Track>()
            val active = mutableMapOf<String, String>()

            fun add(key: String, kind: HistoryKind, observation: HistoryObservation, importedGpx: Boolean = false) {
                val current = active[key] ?: key
                val previous = tracks[current]
                val changed = previous != null && (previous.kind != kind || previous.importedGpx != importedGpx)
                val id = if (changed) "$key-${tracks.size}" else current
                active[key] = id
                tracks.getOrPut(id) { Track(kind, importedGpx, mutableListOf()) }.observations.add(observation)
            }

            body.objects("manualVisits").forEach { row ->
                val id = row.text("id") ?: return@forEach
                val start = row.millis("startMs") ?: return@forEach
                val end = row.millis("endMs")?.takeIf { it >= start } ?: return@forEach
                val point = row.coordinate() ?: return@forEach
                val name = row.text("name") ?: return@forEach
                val kind = ManualLocationKind.VISIT
                val version = runCatching { ManualLocationVersion.read(kind, row) }.getOrNull()
                intervals += HistoryItem(kind.focus(id), kind.itemKind,
                    start, end, listOf(listOf(point)), name = name, manualVersion = version, recordedAt = row.text("recordedAt"))
            }

            body.objects("manualTrips").forEach { row ->
                val id = row.text("id") ?: return@forEach
                val start = row.millis("startMs") ?: return@forEach
                val end = row.millis("endMs")?.takeIf { it > start } ?: return@forEach
                val startPoint = row.coordinate() ?: return@forEach
                val endPoint = row.coordinate("endLatitude", "endLongitude") ?: return@forEach
                val name = row.text("name") ?: return@forEach
                val kind = ManualLocationKind.TRIP
                val version = runCatching { ManualLocationVersion.read(kind, row) }.getOrNull()
                intervals += HistoryItem(kind.focus(id), kind.itemKind, start, end, listOf(listOf(startPoint), listOf(endPoint)),
                    name = name, category = row.text("mode"), manualVersion = version, recordedAt = row.text("recordedAt"))
            }

            body.objects("google").forEach { row ->
                val id = row.text("id") ?: return@forEach
                val start = row.millis("startMs") ?: return@forEach
                val end = row.millis("endMs")?.takeIf { it >= start } ?: return@forEach
                val point = row.coordinate()
                when (row.text("kind")) {
                    "visit" -> intervals += HistoryItem("visit-$id", HistoryKind.VISIT, start, end,
                        listOfNotNull(point?.let(::listOf)), name = row.text("placeName"), visitId = id,
                        visitName = row.optJSONObject("visitName")?.let(VisitNameInfo::read),
                        reusedName = row.text("reusedName"), hasKnownPlaceId = row.text("placeId") != null,
                        sourceOffsets = row.offsets(), googleRecordId = id)
                    "trip" -> {
                        val shape = split(row.optJSONObject("routeEvidence")?.objects("waypoints") ?: emptySequence(),
                            { it.optJSONObject("position")?.coordinate() }, { it.optBoolean("gapBefore") })
                        val endPoint = row.coordinate("endLatitude", "endLongitude")
                        intervals += HistoryItem("trip-$id", HistoryKind.TRIP, start, end,
                            shape + listOfNotNull(point, endPoint).map(::listOf), category = row.text("category"),
                            distanceMeters = row.optDouble("distanceMeters").takeIf { it.isFinite() && it >= 0 },
                            untimed = shape.isNotEmpty(), tripId = id,
                            tripMode = row.optJSONObject("tripMode")?.let(TripModeInfo::read),
                            sourceOffsets = row.offsets(), googleRecordId = id)
                    }
                    "path" -> {
                        val track = row.text("trackId")
                        if (track != null && point != null) add("google-$track", HistoryKind.GOOGLE_PATH,
                            HistoryObservation(start, point, row.optBoolean("gapBefore")))
                    }
                    "position" -> if (point != null) positions += HistoryItem("position-$id", HistoryKind.POSITION,
                        start, start, listOf(listOf(point)), sourceOffsets = row.offsets())
                }
            }

            body.objects("phone").forEach { row ->
                val device = row.text("deviceId") ?: return@forEach
                val session = row.text("sessionId") ?: return@forEach
                val at = row.millis("observedAt") ?: return@forEach
                val point = row.coordinate() ?: return@forEach
                add("phone-$device-$session", if (row.optBoolean("mock")) HistoryKind.SIMULATION else HistoryKind.PHONE,
                    HistoryObservation(at, point, row.optBoolean("gapBefore")), row.optBoolean("importedGpx"))
            }
            tracks.forEach { (id, track) ->
                val points = track.observations
                intervals += HistoryItem(id, track.kind, points.minOf { it.at }, points.maxOf { it.at },
                    split(points.asSequence(), { it.point }, { it.gap }), importedGpx = track.importedGpx,
                    observations = points)
            }
            body.objects("phoneActivity").forEach { row ->
                val id = row.text("id") ?: return@forEach
                val start = row.millis("startMs") ?: return@forEach
                val end = row.millis("endMs")?.takeIf { it > start } ?: return@forEach
                val kind = when (row.text("kind")) {
                    "stop" -> HistoryKind.PHONE_STOP
                    "trip" -> HistoryKind.PHONE_TRIP
                    "gap" -> HistoryKind.PHONE_GAP
                    else -> return@forEach
                }
                val path = split(row.objects("path"), { it.coordinate() }, { false })
                val visitName = row.optJSONObject("visitName")?.let(VisitNameInfo::read)
                intervals += HistoryItem(id, kind, start, end, path, name = visitName?.name,
                    distanceMeters = row.optDouble("distanceMeters").takeIf { it.isFinite() && it >= 0 },
                    arrivalAfterMs = row.millis("arrivalAfterMs")?.takeIf { it < start },
                    departureBeforeMs = row.millis("departureBeforeMs")?.takeIf { it > end },
                    visitId = id.takeIf { kind == HistoryKind.PHONE_STOP }, visitName = visitName,
                    tripId = id.takeIf { kind == HistoryKind.PHONE_TRIP },
                    tripMode = row.optJSONObject("tripMode")?.let(TripModeInfo::read),
                    reusedName = row.text("reusedName"),
                    travelEstimate = row.optJSONObject("travelEstimate")?.let(TravelEstimateInfo::read),
                    sourceOffsets = row.offsets())
            }
            val navigation = body.optJSONObject("navigation")
            return ServerLocationDay(zone, intervals.sortedWith(compareBy(HistoryItem::displayStart, HistoryItem::id)),
                positions, body.optBoolean("truncated"), body.optBoolean("canEditVisitNames"),
                body.optBoolean("canEditLocationCorrections"), body.optBoolean("canEditVisitPosition"),
                body.optBoolean("canReuseVisitNames"), body.optBoolean("hasLocationCalendar"),
                body.optBoolean("canManageManualVisits"), body.optBoolean("canEraseGoogleRecords"), body.optBoolean("hasNearbyVisitSearch"),
                body.optBoolean("hasNearbyVisitSearchRadius"),
                navigation?.text("previous")?.let(LocalDate::parse)?.takeIf { it < day },
                navigation?.text("next")?.let(LocalDate::parse)?.takeIf { it > day },
                body.objects("hours").mapNotNull { row ->
                    val start = row.optLong("startMs", Long.MIN_VALUE)
                    val end = row.optLong("endMs", Long.MIN_VALUE)
                    if (start !in -86_400_000L..253402300799999L || end <= start || end > start + 3_600_000L) null
                    else LocationHourPresence(start, end, row.optBoolean("google"), row.optBoolean("phone"),
                        row.optBoolean("erased"), row.optBoolean("manual"))
                }.toList(), body.optBoolean("canManageManualTrips"), body.optBoolean("hasTripSearch"),
                body.optBoolean("hasSavedPlaces"), body.objects("visitMatches").mapNotNull { row ->
                    val google = row.text("googleVisitId") ?: return@mapNotNull null
                    val phone = row.text("phoneStopId") ?: return@mapNotNull null
                    VisitMatch(google, phone)
                }.toList(), body.objects("tripMatches").mapNotNull { row ->
                    val google = row.text("googleTripId") ?: return@mapNotNull null
                    val phone = row.text("phoneTripId") ?: return@mapNotNull null
                    TripMatch(google, phone)
                }.toList(), hasSavedPlaceRadius = body.optBoolean("hasSavedPlaceRadius"),
                canSaveVisitNameWithPosition = body.optBoolean("canSaveVisitNameWithPosition"),
                hasSavedPlaceSummary = body.optBoolean("hasSavedPlaceSummary"),
                hasTravelSummary = body.optBoolean("hasTravelSummary"),
                hasVisitMap = body.optBoolean("hasVisitMap"))
        }

        private data class Track(val kind: HistoryKind, val importedGpx: Boolean, val observations: MutableList<HistoryObservation>)

        private fun <T> split(items: Sequence<T>, coordinate: (T) -> HistoryCoordinate?, gap: (T) -> Boolean):
            List<List<HistoryCoordinate>> {
            val segments = mutableListOf<List<HistoryCoordinate>>()
            var segment = mutableListOf<HistoryCoordinate>()
            for (item in items) {
                val point = coordinate(item)
                if (point == null || gap(item)) {
                    if (segment.isNotEmpty()) segments += segment
                    segment = mutableListOf()
                }
                if (point != null) segment += point
            }
            if (segment.isNotEmpty()) segments += segment
            return segments
        }

        private fun JSONObject.millis(key: String) = optLong(key, -1).takeIf { it in 0..253402300799999L }
        private fun JSONObject.offsets(): SourceOffsets? {
            val first = optString("startOffsetMinutes").toIntOrNull()?.takeIf { it in -840..840 } ?: return null
            val last = optString("endOffsetMinutes").toIntOrNull()?.takeIf { it in -840..840 } ?: return null
            return SourceOffsets(first, last)
        }
        private fun JSONObject.coordinate(latitude: String = "latitude", longitude: String = "longitude"): HistoryCoordinate? {
            val lat = optDouble(latitude)
            val lon = optDouble(longitude)
            return if (lat in -90.0..90.0 && lon in -180.0..180.0) HistoryCoordinate(lat, lon) else null
        }
    }
}

private fun JSONObject.objects(key: String): Sequence<JSONObject> = (optJSONArray(key) ?: JSONArray()).let { rows ->
    (0 until rows.length()).asSequence().mapNotNull(rows::optJSONObject)
}

private fun JSONObject.text(key: String) = (opt(key) as? String)?.takeIf(String::isNotBlank)

internal sealed interface ServerLocationState<out T> {
    data class Data<T>(val report: T) : ServerLocationState<T>
    data object Loading : ServerLocationState<Nothing>
    data object Unpaired : ServerLocationState<Nothing>
    data object Forbidden : ServerLocationState<Nothing>
    data object Unsupported : ServerLocationState<Nothing>
    data object Unavailable : ServerLocationState<Nothing>
    data object Conflict : ServerLocationState<Nothing>
}

private val locationSnapshotRequests = Mutex()

internal suspend fun loadServerLocationDay(phone: PhoneConnection, day: LocalDate, visit: String? = null,
    offline: OfflineLocationDays? = null, save: Boolean = false): ServerLocationState<ServerLocationDay> {
    val request = { origin: String, token: String -> MobileApi.locationDay(origin, token, day, visit) }
    if (offline == null) return fetchServerLocation(phone, request) { ServerLocationDay.read(day, it) }
    return locationSnapshotRequests.withLock {
        fun fallback() = if (!save) offline.read(day)?.let { ServerLocationState.Data(it) } ?: ServerLocationState.Unavailable
            else ServerLocationState.Unavailable
        if (!phone.isPaired) return@withLock ServerLocationState.Unpaired
        if (!offline.hasNetwork) return@withLock withContext(Dispatchers.IO) { fallback() }
        requestServerLocation(phone, request, onReply = { result ->
            when (result.status) {
                200 -> offline.acceptRevision(result.locationRevision?.takeIf { OfflineLocationDays.validRevision(it) })
                401, 403, 404 -> offline.acceptRevision(null)
            }
        }, onFailure = { problem ->
            when (problem) {
                is SocketException, is SocketTimeoutException, is UnknownHostException -> fallback()
                else -> ServerLocationState.Unavailable
            }
        }) { result, credential ->
            val report = ServerLocationDay.read(day, result.body)
            val revision = result.locationRevision?.takeIf { OfflineLocationDays.validRevision(it) }
            report.copy(canSaveOffline = revision != null && !report.truncated,
                offlineSaved = save && revision != null && !report.truncated && offline.save(day, revision, credential, result.body))
        }
    }
}

internal data class LocationCalendarDay(
    val day: Int, val google: Boolean, val phone: Boolean, val erased: Boolean, val manual: Boolean,
)

internal suspend fun loadServerLocationMonth(phone: PhoneConnection, month: LocalDate) =
    fetchServerLocation(phone, { origin, token -> MobileApi.locationMonth(origin, token, month) }) { body ->
        require(body.getString("month") == month.toString())
        val days = body.getJSONArray("days")
        require(days.length() == month.lengthOfMonth())
        List(days.length()) { index ->
            val row = days.getJSONObject(index)
            require(row.getInt("day") == index + 1)
            LocationCalendarDay(index + 1, row.getBoolean("google"), row.getBoolean("phone"),
                row.getBoolean("erased"), row.optBoolean("manual"))
        }
    }

internal data class PlaceSearchMatch(val id: String, val name: String?, val day: LocalDate, val startMs: Long)
internal data class PlaceSearchPage(val zone: ZoneId, val visits: List<PlaceSearchMatch>, val nextCursor: String?) {
    companion object {
        fun read(body: JSONObject): PlaceSearchPage {
            val visits = body.getJSONArray("visits")
            return PlaceSearchPage(ZoneId.of(body.getString("zone")), List(visits.length()) { index ->
                val match = visits.getJSONObject(index)
                PlaceSearchMatch(match.getString("id"), match.opt("name") as? String, LocalDate.parse(match.getString("day")),
                    match.getLong("startMs"))
            }, if (body.isNull("nextCursor")) null else body.getString("nextCursor"))
        }
    }
}

internal suspend fun loadServerPlaceSearch(phone: PhoneConnection, term: String?, from: LocalDate?, to: LocalDate?, cursor: String?,
    near: HistoryCoordinate? = null, radiusMeters: Int? = null, savedPlace: String? = null) =
    fetchServerLocation(phone, { origin, token ->
        val criteria = JSONObject().put("term", term).put("from", from?.toString()).put("to", to?.toString())
            .put("cursor", cursor).put("includePhoneNames", true).put("savedPlace", savedPlace)
        if (near != null) criteria.put("near", JSONObject().put("latitude", near.latitude).put("longitude", near.longitude)
            .put("radiusMeters", radiusMeters))
        MobileApi.locationSearch(origin, token, criteria)
    }, PlaceSearchPage::read)

internal data class SavedLocationPlace(val id: String, val name: String, val visitId: String, val day: LocalDate,
    val radiusMeters: Int? = null)

internal suspend fun loadServerSavedPlaces(phone: PhoneConnection) = fetchServerLocation(phone, MobileApi::locationPlaces) { body ->
    body.objects("places").map { row ->
        SavedLocationPlace(row.getString("id"), row.getString("name"), row.getString("visitId"),
            LocalDate.parse(row.getString("day")), row.optInt("radiusMeters").takeIf { it in savedPlaceRadiusRange })
    }.toList()
}

internal data class SavedPlaceDay(val day: LocalDate, val visitId: String?, val visits: Int, val arrivalMs: Long?,
    val departureMs: Long?, val stayMs: Long?, val estimated: Boolean, val unknownEnd: Boolean, val erased: Boolean,
    val truncated: Boolean, val hasLocationData: Boolean, val firstDeparture: SavedPlaceTransition?, val lastArrival: SavedPlaceTransition?)

internal data class SavedPlaceTransition(val visitId: String, val visitDay: LocalDate, val fromMs: Long, val toMs: Long) {
    val estimated: Boolean get() = fromMs != toMs
}

internal data class SavedPlaceClockPattern(val days: Int, val estimatedDays: Int, val medianMinute: Int?,
    val firstMinute: Int?, val lastMinute: Int?, val dispersed: Boolean)
internal data class SavedPlaceWeekday(val isoDay: Int, val departure: SavedPlaceClockPattern, val arrival: SavedPlaceClockPattern)
internal data class SavedPlaceSummary(val zone: ZoneId, val days: List<SavedPlaceDay>, val weekdays: List<SavedPlaceWeekday>)

internal suspend fun loadSavedPlaceSummary(phone: PhoneConnection, place: String, from: LocalDate, to: LocalDate) =
    fetchServerLocation(phone, { origin, token -> MobileApi.locationPlaceSummary(origin, token, place, from, to) }) { body ->
        fun JSONObject.transition(key: String) = optJSONObject(key)?.let { time ->
            SavedPlaceTransition(time.getString("visitId"), LocalDate.parse(time.getString("visitDay")),
                time.getLong("fromMs"), time.getLong("toMs"))
        }
        fun JSONObject.pattern(key: String) = getJSONObject(key).let { pattern ->
            fun minute(name: String) = pattern.optInt(name, -1).takeIf { it in 0 until 1_440 }
            SavedPlaceClockPattern(pattern.getInt("days"), pattern.getInt("estimatedDays"), minute("medianMinute"),
                minute("firstMinute"), minute("lastMinute"), pattern.getBoolean("dispersed"))
        }
        SavedPlaceSummary(ZoneId.of(body.getString("zone")), body.objects("days").map { row ->
            SavedPlaceDay(LocalDate.parse(row.getString("day")), row.text("visitId"), row.getInt("visits"),
                row.optLong("arrivalMs", -1).takeIf { it >= 0 }, row.optLong("departureMs", -1).takeIf { it >= 0 },
                row.optLong("stayMs", -1).takeIf { it >= 0 }, row.optBoolean("estimated"), row.optBoolean("unknownEnd"),
                row.optBoolean("erased"), row.optBoolean("truncated"), row.optBoolean("hasLocationData"),
                row.transition("firstDeparture"), row.transition("lastArrival"))
        }.toList(), body.objects("weekdays").map { row ->
            SavedPlaceWeekday(row.getInt("isoDay"), row.pattern("departure"), row.pattern("arrival"))
        }.toList())
    }

internal data class TravelDuration(val durationMs: Long, val phoneEstimateMs: Long)
internal data class TravelSummaryDay(val day: LocalDate, val modes: Map<String, TravelDuration>,
    val hasLocationData: Boolean, val erased: Boolean, val truncated: Boolean)
internal data class TravelSummaryGroup(val classifiedDays: Int, val durationByModeMs: Map<String, Long>)
internal data class TravelSummary(val zone: ZoneId, val days: List<TravelSummaryDay>,
    val weekdays: TravelSummaryGroup, val weekend: TravelSummaryGroup)

internal suspend fun loadTravelSummary(phone: PhoneConnection, from: LocalDate, to: LocalDate) =
    fetchServerLocation(phone, { origin, token -> MobileApi.locationTravelSummary(origin, token, from, to) }) { body ->
        fun group(key: String): TravelSummaryGroup {
            val group = body.getJSONObject(key)
            val modes = group.getJSONObject("durationByModeMs")
            return TravelSummaryGroup(group.getInt("classifiedDays"),
                modes.keys().asSequence().associateWith(modes::getLong))
        }
        TravelSummary(ZoneId.of(body.getString("zone")), body.objects("days").map { row ->
            val modes = row.getJSONObject("modes")
            TravelSummaryDay(LocalDate.parse(row.getString("day")), modes.keys().asSequence().associateWith { key ->
                val duration = modes.getJSONObject(key)
                TravelDuration(duration.getLong("durationMs"), duration.getLong("phoneEstimateMs"))
            }, row.getBoolean("hasLocationData"), row.getBoolean("erased"), row.getBoolean("truncated"))
        }.toList(), group("weekdays"), group("weekend"))
    }

internal data class VisitMapEntry(val id: String, val day: LocalDate, val startMs: Long, val endMs: Long?,
    val name: String?, val source: String)
internal data class VisitMapPin(val id: String, val coordinate: HistoryCoordinate, val visits: List<VisitMapEntry>)
internal data class VisitMapReport(val zone: ZoneId, val daysWithData: Int, val erasedDays: Int, val truncated: Boolean,
    val pins: List<VisitMapPin>, val unmapped: List<VisitMapEntry>)

internal suspend fun loadVisitMap(phone: PhoneConnection, from: LocalDate, to: LocalDate) =
    fetchServerLocation(phone, { origin, token -> MobileApi.locationVisitMap(origin, token, from, to) }) { body ->
        fun entry(row: JSONObject) = VisitMapEntry(row.getString("id"), LocalDate.parse(row.getString("day")),
            row.getLong("startMs"), if (row.isNull("endMs")) null else row.getLong("endMs"), row.text("name"), row.getString("source"))
        VisitMapReport(ZoneId.of(body.getString("zone")), body.getInt("daysWithData"), body.getInt("erasedDays"),
            body.getBoolean("truncated"), body.objects("pins").map { row ->
                VisitMapPin(row.getString("id"), HistoryCoordinate(row.getDouble("latitude"), row.getDouble("longitude")),
                    row.objects("visits").map(::entry).toList())
            }.toList(), body.objects("unmapped").map(::entry).toList())
    }

internal data class TripSearchCriteria(val term: String?, val from: LocalDate?, val to: LocalDate?, val mode: String?, val source: String?)

internal data class ServerTripMatch(val place: PlaceSearchMatch, val endMs: Long, val source: String, val mode: String, val corrected: Boolean)

internal data class ServerTripSearchPage(val zone: ZoneId, val trips: List<ServerTripMatch>, val nextCursor: String?, val truncated: Boolean) {
    companion object {
        fun read(body: JSONObject) = ServerTripSearchPage(ZoneId.of(body.getString("zone")),
            body.objects("trips").map { row ->
                val match = PlaceSearchMatch(row.getString("id"), row.text("name"), LocalDate.parse(row.getString("day")), row.getLong("startMs"))
                ServerTripMatch(match, row.getLong("endMs"), row.getString("source"), row.getString("mode"),
                    row.optBoolean("modeCorrected"))
            }.toList(), body.text("nextCursor"), body.optBoolean("truncated"))
    }
}

internal suspend fun loadServerTripSearch(phone: PhoneConnection, criteria: TripSearchCriteria, cursor: String?) =
    fetchServerLocation(phone, { origin, token ->
        val query = JSONObject().put("term", criteria.term).put("from", criteria.from?.toString())
            .put("to", criteria.to?.toString()).put("mode", criteria.mode).put("source", criteria.source).put("cursor", cursor)
        MobileApi.tripSearch(origin, token, query)
    }, ServerTripSearchPage::read)

internal suspend fun saveServerVisitName(phone: PhoneConnection, day: LocalDate, id: String, name: String?, revision: String?,
    reuseName: Boolean?, radiusMeters: Int? = null) =
    fetchServerLocation(phone, { origin, token ->
        val edit = JSONObject().put("day", day.toString()).put("visitId", id)
            .put("name", name ?: JSONObject.NULL).put("revision", revision).put("reuseName", reuseName)
            .put("radiusMeters", radiusMeters)
        MobileApi.post(origin, "location-history/visit-name", edit, token)
    }, VisitNameInfo::read)

internal suspend fun saveServerVisitTime(phone: PhoneConnection, day: LocalDate, id: String,
    arrivalMs: Long?, departureMs: Long?, revision: String?) =
    fetchServerLocation(phone, { origin, token ->
        val edit = JSONObject().put("day", day.toString()).put("visitId", id)
            .put("arrivalMs", arrivalMs ?: JSONObject.NULL).put("departureMs", departureMs ?: JSONObject.NULL)
            .put("revision", revision)
        MobileApi.post(origin, "location-history/visit-time", edit, token)
    }, VisitNameInfo::read)

internal suspend fun saveServerTripMode(phone: PhoneConnection, day: LocalDate, id: String, mode: String?, revision: String?) =
    fetchServerLocation(phone, { origin, token ->
        val edit = JSONObject().put("day", day.toString()).put("tripId", id)
            .put("mode", mode ?: JSONObject.NULL).put("revision", revision)
        MobileApi.post(origin, "location-history/trip-mode", edit, token)
    }, TripModeInfo::read)

internal suspend fun saveServerVisitPosition(phone: PhoneConnection, day: LocalDate, id: String,
    position: HistoryCoordinate?, revision: String?, name: String? = null) =
    fetchServerLocation(phone, { origin, token ->
        val edit = JSONObject().put("day", day.toString()).put("visitId", id)
            .put("latitude", position?.latitude ?: JSONObject.NULL).put("longitude", position?.longitude ?: JSONObject.NULL)
            .put("revision", revision).put("name", name)
        MobileApi.post(origin, "location-history/visit-position", edit, token)
    }, VisitNameInfo::read)

internal suspend fun saveServerManualLocation(phone: PhoneConnection, kind: ManualLocationKind, id: UUID, revision: UUID?,
    name: String, start: Long, end: Long, pin: HistoryCoordinate, endPin: HistoryCoordinate?, mode: String?) =
    fetchServerLocation(phone, { origin, token ->
        val body = JSONObject().put("id", id.toString()).put("revision", revision?.toString())
            .put("name", name).put("startMs", start).put("endMs", end)
            .put("latitude", pin.latitude).put("longitude", pin.longitude)
        if (endPin != null)
            body.put("endLatitude", endPin.latitude).put("endLongitude", endPin.longitude).put("mode", mode)
        MobileApi.post(origin, kind.path, body, token)
    }) { ManualLocationVersion.read(kind, it) }

internal suspend fun eraseServerManualLocation(phone: PhoneConnection, version: ManualLocationVersion) =
    fetchServerLocation(phone, { origin, token ->
        MobileApi.eraseManualLocation(origin, token, version)
    }) { Unit }

internal suspend fun eraseServerGoogleRecord(phone: PhoneConnection, id: String, revision: String) =
    fetchServerLocation(phone, { origin, token -> MobileApi.eraseGoogleRecord(origin, token, id, revision) }) { Unit }

internal suspend fun loadServerLocationPeriod(phone: PhoneConnection, from: LocalDate, to: LocalDate,
    accept: (LocalDate, ServerLocationDay) -> Unit): ServerLocationState<Unit> {
    val context = currentCoroutineContext()
    return fetchServerLocation(phone, { origin, token ->
        MobileApi.locationPeriod(origin, token, from, to) { day, body ->
            context.ensureActive()
            accept(day, ServerLocationDay.read(day, body))
        }
    }) { Unit }
}

internal suspend fun <T> fetchServerLocation(phone: PhoneConnection, request: (String, String) -> MobileApi.Reply,
    parse: (JSONObject) -> T): ServerLocationState<T> = requestServerLocation(phone, request) { reply, _ -> parse(reply.body) }

private suspend fun <T> requestServerLocation(phone: PhoneConnection, request: (String, String) -> MobileApi.Reply,
    onReply: (MobileApi.Reply) -> Unit = {},
    onFailure: (Exception) -> ServerLocationState<T> = { ServerLocationState.Unavailable },
    parse: (MobileApi.Reply, String) -> T): ServerLocationState<T> = withContext(Dispatchers.IO) {
    val origin = phone.origin ?: return@withContext ServerLocationState.Unpaired
    val credential = phone.preferences.getString("credential", null) ?: return@withContext ServerLocationState.Unpaired
    try {
        val result = request(origin, phone.readToken(credential))
        currentCoroutineContext().ensureActive()
        if (phone.preferences.getString("credential", null) != credential) return@withContext ServerLocationState.Unpaired
        onReply(result)
        when (result.status) {
            200, 204 -> ServerLocationState.Data(parse(result, credential))
            401 -> { phone.forgetIfCurrent(credential); ServerLocationState.Unpaired }
            403 -> ServerLocationState.Forbidden
            404 -> ServerLocationState.Unsupported
            409, 410, 412 -> ServerLocationState.Conflict
            else -> ServerLocationState.Unavailable
        }
    } catch (cancelled: CancellationException) {
        throw cancelled
    } catch (problem: Exception) {
        if (phone.preferences.getString("credential", null) != credential) ServerLocationState.Unpaired else onFailure(problem)
    }
}
