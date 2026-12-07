package ink.roes.lifeline

import android.util.Xml
import java.io.OutputStream
import java.math.BigDecimal
import java.time.Instant
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive

private const val gpxNamespace = "http://www.topografix.com/GPX/1/1"

internal suspend fun writeRouteGpx(fixes: List<RouteExportFix>, output: OutputStream) {
    require(fixes.isNotEmpty()) { "A GPX export requires at least one route observation." }
    val context = currentCoroutineContext()
    val xml = Xml.newSerializer()
    xml.setOutput(output, "UTF-8")
    xml.startDocument("UTF-8", true)
    xml.setPrefix("", gpxNamespace)
    xml.startTag(gpxNamespace, "gpx").attribute(null, "version", "1.1").attribute(null, "creator", "Lifeline")
    xml.startTag(gpxNamespace, "trk")
    var segmentOpen = false
    for (fix in fixes) {
        context.ensureActive()
        if (!segmentOpen || fix.startsSegment) {
            if (segmentOpen) xml.endTag(gpxNamespace, "trkseg")
            xml.startTag(gpxNamespace, "trkseg")
            segmentOpen = true
        }
        // GPX 1.1 represents the date line as -180 and uses decimal coordinates.
        val longitude = if (fix.longitude == 180.0) -180.0 else fix.longitude
        xml.startTag(gpxNamespace, "trkpt")
            .attribute(null, "lat", BigDecimal.valueOf(fix.latitude).toPlainString())
            .attribute(null, "lon", BigDecimal.valueOf(longitude).toPlainString())
        xml.startTag(gpxNamespace, "time").text(Instant.ofEpochMilli(fix.observedAt).toString()).endTag(gpxNamespace, "time")
        xml.endTag(gpxNamespace, "trkpt")
    }
    xml.endTag(gpxNamespace, "trkseg")
    xml.endTag(gpxNamespace, "trk")
    xml.endTag(gpxNamespace, "gpx")
    xml.endDocument()
}
