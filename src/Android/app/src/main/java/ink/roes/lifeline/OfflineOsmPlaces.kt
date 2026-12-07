package ink.roes.lifeline

import java.io.File
import java.io.IOException
import kotlin.math.abs
import kotlin.math.floor
import kotlin.math.log2
import kotlin.math.roundToLong
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext
import org.mapsforge.core.model.LatLong
import org.mapsforge.core.model.Tile
import org.mapsforge.core.util.LatLongUtils
import org.mapsforge.core.util.MercatorProjection
import org.mapsforge.map.reader.MapFile

internal data class OsmPlaceSuggestion(val name: String, val position: HistoryCoordinate, val distanceMeters: Double)

private val pointOfInterestKeys = setOf("amenity", "shop", "tourism", "leisure", "railway", "public_transport",
    "historic", "office", "craft", "aeroway", "man_made", "natural", "healthcare", "sport")

internal suspend fun findOfflineOsmPlaces(file: File, recorded: HistoryCoordinate): List<OsmPlaceSuggestion> =
    withContext(Dispatchers.IO) {
        val radius = 150
        val mercatorLimit = 85.051128
        if (recorded.latitude !in -mercatorLimit..mercatorLimit || recorded.longitude !in -180.0..180.0)
            return@withContext emptyList()

        val latitudeMargin = LatLongUtils.latitudeDistance(radius)
        val longitudeMargin = LatLongUtils.longitudeDistance(radius, abs(recorded.latitude) + latitudeMargin)
        // Keep the search window within two tiles per axis, including high-latitude locations.
        val zoom = minOf(17, floor(log2(360 / (2 * longitudeMargin))).toInt()).toByte()
        val tileCount = 1 shl zoom.toInt()
        fun tileX(longitude: Double) = floor((longitude + 180) * tileCount / 360).toInt()
        val xRange = tileX(recorded.longitude - longitudeMargin)..tileX(recorded.longitude + longitudeMargin)
        val north = MercatorProjection.latitudeToTileY((recorded.latitude + latitudeMargin).coerceAtMost(mercatorLimit), zoom)
        val south = MercatorProjection.latitudeToTileY((recorded.latitude - latitudeMargin).coerceAtLeast(-mercatorLimit), zoom)
        val origin = LatLong(recorded.latitude, recorded.longitude)
        val candidates = mutableListOf<OsmPlaceSuggestion>()
        val map = MapFile(file, "nl")
        try {
            for (x in xRange) for (y in north..south) {
                ensureActive()
                val tile = Tile(Math.floorMod(x, tileCount), y, zoom, 256)
                if (!map.supportsTile(tile)) continue
                val points = map.readPoiData(tile)?.pois ?: throw IOException("The map tile could not be read.")
                for (point in points) {
                    if (point.tags.none { it.key in pointOfInterestKeys }) continue
                    val name = point.tags.firstOrNull { it.key == "name" }?.value?.trim() ?: continue
                    if (name.isBlank() || name.length > 160 || name.any(Char::isISOControl)) continue
                    val distance = LatLongUtils.sphericalDistance(origin, point.position)
                    if (distance <= radius) candidates += OsmPlaceSuggestion(
                        name, HistoryCoordinate(point.position.latitude, point.position.longitude), distance)
                }
            }
        } finally {
            map.close()
        }
        candidates.sortedWith(compareBy(OsmPlaceSuggestion::distanceMeters, OsmPlaceSuggestion::name))
            .distinctBy { Triple(it.name.lowercase(), (it.position.latitude * 100_000).roundToLong(),
                (it.position.longitude * 100_000).roundToLong()) }
            .take(5)
    }
