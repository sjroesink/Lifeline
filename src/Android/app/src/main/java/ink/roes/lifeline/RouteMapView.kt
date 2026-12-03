package ink.roes.lifeline

import android.content.Context
import androidx.core.view.doOnLayout
import java.io.File
import kotlin.math.abs
import org.mapsforge.core.graphics.Style
import org.mapsforge.core.model.BoundingBox
import org.mapsforge.core.model.Dimension
import org.mapsforge.core.model.LatLong
import org.mapsforge.core.util.LatLongUtils
import org.mapsforge.map.android.graphics.AndroidGraphicFactory
import org.mapsforge.map.android.view.MapView
import org.mapsforge.map.layer.GroupLayer
import org.mapsforge.map.layer.cache.InMemoryTileCache
import org.mapsforge.map.layer.overlay.FixedPixelCircle
import org.mapsforge.map.layer.overlay.Circle
import org.mapsforge.map.layer.overlay.Polyline
import org.mapsforge.map.layer.renderer.TileRendererLayer
import org.mapsforge.map.reader.MapFile
import org.mapsforge.map.rendertheme.internal.MapsforgeThemes

internal class RouteMapView(context: Context, region: File?) : MapView(context) {
    private val graphics = AndroidGraphicFactory.INSTANCE
    private var trace = GroupLayer()
    private var boundaries = GroupLayer()
    private var plottedPlaces: List<NamedPlace>? = null
    private var plotted: List<MapFix>? = null
    private var regionBounds: BoundingBox? = null
    private var fitRequest = -1
    val unreadableRegion: Boolean

    init {
        isClickable = true
        setBuiltInZoomControls(true)
        setZoomLevelMin(1)
        setZoomLevelMax(20)
        setZoomLevel(2)
        val source = region?.let { runCatching { MapFile(it) }.getOrNull() }
        unreadableRegion = region != null && source == null
        if (source != null) {
            regionBounds = source.boundingBox()
            val layer = TileRendererLayer(InMemoryTileCache(48), source, model.mapViewPosition, graphics)
            layer.setXmlRenderTheme(MapsforgeThemes.DEFAULT)
            layerManager.layers.add(layer)
        }
        layerManager.layers.add(boundaries)
        layerManager.layers.add(trace)
    }

    fun displayPlaces(places: List<NamedPlace>) {
        if (plottedPlaces == places) return
        val stroke = graphics.createPaint().apply {
            color = android.graphics.Color.rgb(24, 97, 105)
            setStyle(Style.STROKE)
            strokeWidth = 2f * resources.displayMetrics.density
        }
        val fill = graphics.createPaint().apply { color = android.graphics.Color.argb(36, 24, 97, 105) }
        val circles = GroupLayer()
        for (place in places) {
            circles.layers.add(Circle(LatLong(place.latitude, place.longitude), place.radiusMeters.toFloat(), fill, stroke))
        }
        val layers = layerManager.layers
        val index = layers.indexOf(boundaries)
        layers.remove(boundaries, false)
        layers.add(index, circles)
        boundaries = circles
        plottedPlaces = places
    }

    fun display(fixes: List<MapFix>, request: Int) {
        val firstFixes = plotted.isNullOrEmpty() && fixes.isNotEmpty()
        if (plotted !== fixes) {
            val replacement = GroupLayer()
            val line = graphics.createPaint().apply {
                color = android.graphics.Color.rgb(125, 22, 111)
                setStyle(Style.STROKE)
                strokeWidth = 3.5f * resources.displayMetrics.density
            }
            val dot = graphics.createPaint().apply { color = line.color }
            var segment = mutableListOf<LatLong>()
            fun finishSegment() {
                if (segment.size == 1) replacement.layers.add(FixedPixelCircle(segment.first(), 4f, dot, null))
                if (segment.size > 1) replacement.layers.add(Polyline(line, graphics).apply { addPoints(segment) })
                segment = mutableListOf()
            }
            for (fix in fixes) {
                if (fix.startsSegment || (segment.isNotEmpty() && abs(fix.longitude - segment.last().longitude) > 180))
                    finishSegment()
                segment.add(LatLong(fix.latitude.coerceIn(-85.051128, 85.051128), fix.longitude))
            }
            finishSegment()
            layerManager.layers.remove(trace, false)
            layerManager.layers.add(replacement)
            trace = replacement
            plotted = fixes
        }
        if (firstFixes || fitRequest != request) {
            fitRequest = request
            val bounds = if (fixes.isEmpty()) regionBounds else BoundingBox(fixes.map {
                LatLong(it.latitude.coerceIn(-85.051128, 85.051128), it.longitude)
            })
            if (bounds != null) doOnLayout {
                setCenter(bounds.centerPoint)
                val area = Dimension((width * 0.85).toInt().coerceAtLeast(1), (height * 0.85).toInt().coerceAtLeast(1))
                val zoom = if (bounds.minLatitude == bounds.maxLatitude && bounds.minLongitude == bounds.maxLongitude) 16
                    else LatLongUtils.zoomForBounds(area, bounds, model.displayModel.tileSize).toInt()
                setZoomLevel(zoom.coerceIn(1, 17).toByte())
            }
        }
    }
}
