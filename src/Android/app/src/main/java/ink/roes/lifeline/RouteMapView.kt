package ink.roes.lifeline

import android.content.Context
import androidx.core.view.doOnLayout
import java.io.File
import kotlin.math.abs
import org.mapsforge.core.graphics.Style
import org.mapsforge.core.graphics.Paint
import org.mapsforge.core.model.BoundingBox
import org.mapsforge.core.model.Dimension
import org.mapsforge.core.model.LatLong
import org.mapsforge.core.model.Point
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
    private var plottedHistory: List<HistoryItem>? = null
    private var historySelection: String? = null
    private val historyPaints = mutableMapOf<Pair<HistoryKind, Boolean>, HistoryPaints>()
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
            replaceTrace(replacement)
            plotted = fixes
        }
        if (firstFixes || fitRequest != request) {
            fitRequest = request
            fitBounds(fixes.map {
                LatLong(it.latitude.coerceIn(-85.051128, 85.051128), it.longitude)
            })
        }
    }

    fun displayHistory(items: List<HistoryItem>, selected: String?, focus: String?, request: Int,
        initialPosition: HistoryCoordinate? = null, select: (String) -> Unit) {
        val changed = plottedHistory !== items
        if (changed || historySelection != selected) {
            val replacement = GroupLayer()
            val order = items.sortedBy { item ->
                when {
                    item.id == selected -> 3
                    item.kind.isVisit -> 2
                    item.kind == HistoryKind.PHONE_TRIP -> 1
                    else -> 0
                }
            }
            for (item in order) {
                val highlighted = item.id == selected
                val paints = historyPaints.getOrPut(item.kind to highlighted) { paints(item.kind, highlighted) }
                for (path in item.displayPaths) {
                    val points = path.map(::latLong)
                    var head = 0
                    for (index in 1 until points.size) {
                        if (abs(points[index].longitude - points[index - 1].longitude) > 180) {
                            addShape(replacement, points.subList(head, index), item, highlighted, paints, select)
                            head = index
                        }
                    }
                    addShape(replacement, points.subList(head, points.size), item, highlighted, paints, select)
                }
            }
            replaceTrace(replacement)
            plottedHistory = items
            historySelection = selected
        }
        if (changed || fitRequest != request) {
            fitRequest = request
            if (initialPosition != null) {
                setCenter(latLong(initialPosition))
                setZoomLevel(15)
            } else {
                val visible = if (focus == null) items else items.filter { it.id == focus }
                fitBounds(visible.flatMap { it.displayPaths.flatten() }.map(::latLong))
            }
        }
    }

    private data class HistoryPaints(val line: Paint, val dot: Paint, val rim: Paint)

    private fun paints(kind: HistoryKind, highlighted: Boolean): HistoryPaints {
        val density = resources.displayMetrics.density
        val color = when (kind) {
            HistoryKind.VISIT, HistoryKind.PHONE_STOP -> 0xFF176451
            HistoryKind.MANUAL_VISIT, HistoryKind.MANUAL_TRIP -> 0xFF8A671B
            HistoryKind.PHONE, HistoryKind.PHONE_TRIP -> 0xFFAA461D
            HistoryKind.SIMULATION, HistoryKind.PHONE_GAP -> 0xFF68717E
            else -> 0xFF6741A4
        }.toInt()
        val line = graphics.createPaint().apply {
            this.color = color
            setStyle(Style.STROKE)
            strokeWidth = (if (highlighted) 5f else if (kind == HistoryKind.PHONE) 2f else 3.2f) * density
            if (kind == HistoryKind.TRIP || kind == HistoryKind.SIMULATION)
                setDashPathEffect(floatArrayOf(7f * density, 5f * density))
        }
        val dot = graphics.createPaint().apply { this.color = color }
        val rim = graphics.createPaint().apply {
            this.color = android.graphics.Color.WHITE
            setStyle(Style.STROKE)
            strokeWidth = (if (highlighted) 2.5f else 1.5f) * density
        }
        return HistoryPaints(line, dot, rim)
    }

    private fun addShape(group: GroupLayer, points: List<LatLong>, item: HistoryItem, highlighted: Boolean,
        paints: HistoryPaints, select: (String) -> Unit) {
        if (points.size == 1) {
            val position = points.single()
            val size = when {
                highlighted -> 8f
                item.kind.isVisit -> 6.5f
                item.kind == HistoryKind.POSITION -> 3f
                else -> 4.5f
            }
            group.layers.add(object : FixedPixelCircle(position, size * resources.displayMetrics.density, paints.dot, paints.rim) {
                override fun onTap(tapLatLong: LatLong?, layerXY: Point?, tapXY: Point?): Boolean {
                    if (tapXY == null) return false
                    val center = mapViewProjection.toPixels(position) ?: return false
                    if (!contains(center, tapXY, this@RouteMapView)) return false
                    select(item.id)
                    return true
                }
            })
        } else if (points.size > 1) {
            group.layers.add(object : Polyline(paints.line, graphics) {
                override fun onTap(tapLatLong: LatLong?, layerXY: Point?, tapXY: Point?): Boolean {
                    if (tapXY == null || !contains(tapXY, this@RouteMapView)) return false
                    select(item.id)
                    return true
                }
            }.apply { addPoints(points) })
        }
    }

    private fun replaceTrace(replacement: GroupLayer) {
        layerManager.layers.remove(trace, false)
        layerManager.layers.add(replacement)
        trace = replacement
    }

    private fun latLong(point: HistoryCoordinate) = LatLong(point.latitude.coerceIn(-85.051128, 85.051128), point.longitude)

    private fun fitBounds(points: List<LatLong>) {
        val bounds = if (points.isEmpty()) regionBounds else BoundingBox(points)
        if (bounds != null) doOnLayout {
            setCenter(bounds.centerPoint)
            val area = Dimension((width * 0.85).toInt().coerceAtLeast(1), (height * 0.85).toInt().coerceAtLeast(1))
            val zoom = if (bounds.minLatitude == bounds.maxLatitude && bounds.minLongitude == bounds.maxLongitude) 16
                else LatLongUtils.zoomForBounds(area, bounds, model.displayModel.tileSize).toInt()
            setZoomLevel(zoom.coerceIn(1, 17).toByte())
        }
    }
}
