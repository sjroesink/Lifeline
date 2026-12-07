package ink.roes.lifeline

import android.graphics.Rect
import android.os.Bundle
import android.os.ParcelFileDescriptor
import android.os.SystemClock
import android.util.Base64
import android.view.InputDevice
import android.view.MotionEvent
import android.view.View
import android.view.ViewGroup
import android.view.accessibility.AccessibilityNodeInfo
import androidx.test.core.app.ActivityScenario
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import java.io.ByteArrayInputStream
import java.security.KeyStore
import java.security.cert.CertificateFactory
import java.time.Duration
import java.time.LocalDate
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import java.util.Locale
import javax.net.ssl.HttpsURLConnection
import javax.net.ssl.SSLContext
import javax.net.ssl.TrustManagerFactory
import kotlin.math.roundToInt
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Assume.assumeTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.mapsforge.core.model.LatLong
import org.mapsforge.map.layer.GroupLayer
import org.mapsforge.map.layer.overlay.FixedPixelCircle
import org.mapsforge.map.layer.overlay.Polyline

@RunWith(AndroidJUnit4::class)
class ServerLocationMapTest {
    @Test
    fun dayKeepsTimeEvidenceAndDoesNotConnectTripEndpoints() {
        val day = LocalDate.parse("2024-10-27")
        val report = ServerLocationDay.read(day, JSONObject("""
            {"day":"2024-10-27","zone":"Europe/Amsterdam","google":[
              {"id":"a","kind":"trip","startMs":1729988000000,"endMs":1729988120000,
               "startOffsetMinutes":-300,"endOffsetMinutes":60,
               "latitude":52,"longitude":5,"endLatitude":52.01,"endLongitude":5.01},
              {"id":"b","kind":"trip","startMs":1729988200000,"endMs":1729988300000,
               "category":"IN_TRAIN","routeEvidence":{"waypoints":[
                {"position":{"latitude":52,"longitude":5},"gapBefore":true},
                {"position":{"latitude":52.025,"longitude":5.02}}]}},
              {"id":"c","kind":"position","startMs":1729988400000,"endMs":1729988400000,"latitude":52,"longitude":5},
              {"id":"visit-fixture","kind":"visit","startMs":1729988000000,"endMs":1729988600000,"latitude":52,"longitude":5}
            ],"manualVisits":[
              {"id":"80babdb8-0703-4f69-bee0-8a383546ac71","name":"Fixture manual stop",
               "startMs":"1729988200000","endMs":"1729988300000","latitude":52.01,"longitude":5.04}
            ],"manualTrips":[
              {"id":"80babdb8-0703-4f69-bee0-8a383546ac71","name":"Fixture manual trip",
               "startMs":1729988200000,"endMs":1729988300000,"latitude":52.01,"longitude":5.04,
               "endLatitude":52.023,"endLongitude":5.06,"mode":"IN_FERRY",
               "revision":"18387fa5-9d8b-4683-96d2-8d641c5a7996"}
            ],"phone":[
              {"deviceId":"d","sessionId":"route","observedAt":1729988000001,"latitude":52,"longitude":5},
              {"deviceId":"d","sessionId":"route","observedAt":1729988000002,"latitude":52.05,"longitude":5,"gapBefore":true},
              {"deviceId":"d","sessionId":"route","observedAt":1729988000003,"latitude":52.1,"longitude":5,"mock":true}
            ],"phoneActivity":[
              {"kind":"stop","id":"p-stop","startMs":1729988000000,"endMs":1729988600000,
               "arrivalAfterMs":1729987990000,"departureBeforeMs":1729988610000,"path":[{"latitude":52,"longitude":5}]},
              {"kind":"trip","id":"p-trip","startMs":1729988000000,"endMs":1729988120000,
               "path":[{"latitude":52,"longitude":5},{"latitude":52.01,"longitude":5.01}]},
              {"kind":"gap","id":"p-gap","startMs":1729988600000,"endMs":1729988700000,"path":[]}
            ],"visitMatches":[{"googleVisitId":"visit-fixture","phoneStopId":"p-stop"},
              {"googleVisitId":"b","phoneStopId":"p-gap"}],"tripMatches":[{"googleTripId":"a","phoneTripId":"p-trip"},
              {"googleTripId":"b","phoneTripId":"p-gap"},{"googleTripId":"missing","phoneTripId":"p-trip"}]}
        """))
        assertEquals("Europe/Amsterdam", report.zone.id)
        assertTrue(report.hours.isEmpty())
        assertEquals(listOf(1, 1), report.intervals.single { it.id == "trip-a" }.paths.map { it.size })
        val trip = report.intervals.single { it.id == "trip-a" }
        assertEquals("a", trip.googleRecordId)
        assertEquals(SourceOffsets(-300, 60), trip.sourceOffsets)
        val clocks = requireNotNull(trip.sourceTimes(ZoneId.of("Europe/Amsterdam"), Locale.UK))
        assertTrue(clocks.contains("26 Oct 2024") && clocks.contains("27 Oct 2024") &&
            clocks.contains("UTC-05:00") && clocks.endsWith("UTC+01:00"))
        val inferred = report.intervals.single { it.id == "trip-b" }
        assertTrue(inferred.untimed)
        assertEquals(2, inferred.paths.single().size)
        assertEquals(listOf(1, 1), report.intervals.single { it.kind == HistoryKind.PHONE }.paths.map { it.size })
        assertEquals(1, report.intervals.count { it.kind == HistoryKind.SIMULATION })
        assertEquals(HistoryKind.POSITION, report.positions.single().kind)
        val stop = report.intervals.single { it.kind == HistoryKind.PHONE_STOP }
        assertNull(stop.googleRecordId)
        val groups = report.timelineGroups()
        val matched = groups.single { group -> group.any { it.id == "p-stop" } }
        assertEquals(setOf(HistoryKind.VISIT, HistoryKind.PHONE_STOP), matched.map { it.kind }.toSet())
        assertEquals("visit-fixture", matched.single { it.kind == HistoryKind.VISIT }.googleRecordId)
        val matchedTrip = groups.single { group -> group.any { it.id == "p-trip" } }
        assertEquals(setOf("trip-a", "p-trip"), matchedTrip.map { it.id }.toSet())
        assertEquals(listOf(1, 1), matchedTrip.single { it.kind == HistoryKind.TRIP }.displayPaths.map { it.size })
        assertEquals(2, matchedTrip.single { it.kind == HistoryKind.PHONE_TRIP }.displayPaths.single().size)
        assertEquals(report.intervals.toSet(), groups.flatten().toSet())
        assertEquals(1729987990000L, stop.arrivalAfterMs)
        assertEquals(1729988610000L, stop.departureBeforeMs)
        assertEquals(HistoryCoordinate(52.0, 5.0), stop.paths.single().single())
        assertTrue(report.intervals.single { it.kind == HistoryKind.PHONE_GAP }.paths.isEmpty())
        val manual = report.intervals.single { it.kind == HistoryKind.MANUAL_VISIT }
        assertEquals("manual-80babdb807034f69bee08a383546ac71", manual.id)
        assertEquals("Fixture manual stop", manual.name)
        assertEquals(1729988200000L, manual.displayStart)
        assertEquals(1729988300000L, manual.displayEnd)
        assertEquals(HistoryCoordinate(52.01, 5.04), manual.displayPaths.single().single())
        assertNull(manual.visitId)
        val manualTrip = report.intervals.single { it.kind == HistoryKind.MANUAL_TRIP }
        assertEquals("manual-trip-80babdb807034f69bee08a383546ac71", manualTrip.id)
        assertEquals("Fixture manual trip", manualTrip.name)
        assertEquals("IN_FERRY", manualTrip.category)
        assertEquals(1729988200000L, manualTrip.displayStart)
        assertEquals(1729988300000L, manualTrip.displayEnd)
        assertEquals(listOf(listOf(HistoryCoordinate(52.01, 5.04)), listOf(HistoryCoordinate(52.023, 5.06))), manualTrip.displayPaths)
        assertNull(manualTrip.tripId)
        assertEquals(manualTrip.id, manualTrip.manualVersion?.focus)
        assertEquals(ManualLocationKind.TRIP, manualTrip.manualVersion?.kind)
        assertFalse(report.canManageManualTrips)
    }

    @Test
    fun repeatedWallClockHoursKeepTheirSeparateSources() {
        val report = ServerLocationDay.read(LocalDate.parse("2024-10-27"), JSONObject("""
            {"day":"2024-10-27","zone":"Europe/Amsterdam","hours":[
              {"startMs":1729987200000,"endMs":1729990800000,"google":true,"phone":false,"erased":false,"manual":false},
              {"startMs":1729990800000,"endMs":1729994400000,"google":true,"phone":true,"erased":false,"manual":true},
              {"startMs":1729994400000,"endMs":1729994400000,"erased":true}
            ]}
        """))
        assertEquals(2, report.hours.size)
        assertEquals(report.hours[0].endMs, report.hours[1].startMs)
        assertTrue(report.hours[0].google && !report.hours[0].phone)
        assertTrue(report.hours[1].phone && report.hours[1].manual && !report.hours[1].erased)
    }

    @Test
    fun optionalServerGrantControlsWhatTheNativeMapCanRead() {
        val args = InstrumentationRegistry.getArguments()
        val code = args.getString("locationPairingCode")
        assumeTrue("Requires a disposable Lifeline server and emulator.", code != null)
        val port = requireNotNull(args.getString("serverPort")).toInt()
        require(port in 1024..65535)
        val day = LocalDate.parse(requireNotNull(args.getString("serverDay")))
        val expectSearch = args.getString("expectSearch") == "true"
        val expectNames = args.getString("expectNames") == "true"
        val expectCorrections = args.getString("expectCorrections") == "true"
        val expectReuse = args.getString("expectReuse") == "true"
        val expectCalendar = args.getString("expectCalendar") == "true"
        val expectLongSearch = args.getString("expectLongSearch") == "true"
        val expectedOfflineMapHash = args.getString("offlineMapHash")
        val instrument = InstrumentationRegistry.getInstrumentation()
        val app = instrument.targetContext
        val phone = PhoneConnection(app)
        val certificate = CertificateFactory.getInstance("X.509").generateCertificate(ByteArrayInputStream(
            Base64.decode(requireNotNull(args.getString("certificate")), Base64.DEFAULT)))
        val store = KeyStore.getInstance(KeyStore.getDefaultType()).apply { load(null); setCertificateEntry("test-host", certificate) }
        val trust = TrustManagerFactory.getInstance(TrustManagerFactory.getDefaultAlgorithm()).apply { init(store) }
        val tls = SSLContext.getInstance("TLS").apply { init(null, trust.trustManagers, null) }
        val original = HttpsURLConnection.getDefaultSSLSocketFactory()

        fun signal(phase: String) = instrument.sendStatus(3, Bundle().apply { putString("locationTimelinePhase", phase) })
        fun findNode(predicate: (AccessibilityNodeInfo) -> Boolean): AccessibilityNodeInfo? {
            val root = instrument.uiAutomation.rootInActiveWindow ?: return null
            val nodes = ArrayDeque<AccessibilityNodeInfo>().apply { add(root) }
            while (nodes.isNotEmpty()) {
                val node = nodes.removeFirst()
                if (node.isVisibleToUser && predicate(node)) return node
                for (index in 0 until node.childCount) node.getChild(index)?.let(nodes::add)
            }
            return null
        }
        fun find(text: String) = findNode { node ->
            node.text?.contains(text) == true || node.contentDescription?.contains(text) == true
        }
        fun waitFor(text: String, timeoutMillis: Long = 15_000): AccessibilityNodeInfo {
            val timeout = SystemClock.uptimeMillis() + timeoutMillis
            do {
                find(text)?.let { return it }
                SystemClock.sleep(100)
            } while (SystemClock.uptimeMillis() < timeout)
            throw AssertionError("Expected the fixture location UI element: $text")
        }
        fun click(text: String) {
            val timeout = SystemClock.uptimeMillis() + 15_000
            do {
                val node = find(text)
                val button = generateSequence(node) { it.parent }.firstOrNull { it.isClickable && it.isEnabled }
                if (button?.performAction(AccessibilityNodeInfo.ACTION_CLICK) == true) return
                SystemClock.sleep(100)
            } while (SystemClock.uptimeMillis() < timeout)
            val labels = mutableListOf<String>()
            findNode { node -> node.text?.toString()?.let(labels::add); false }
            throw AssertionError("Expected an enabled fixture location action: $text. Visible labels: $labels")
        }
        fun tap(x: Float, y: Float) {
            val time = SystemClock.uptimeMillis()
            for (action in intArrayOf(MotionEvent.ACTION_DOWN, MotionEvent.ACTION_UP)) {
                val event = MotionEvent.obtain(time, SystemClock.uptimeMillis(), action, x, y, 0)
                event.source = InputDevice.SOURCE_TOUCHSCREEN
                try { assertTrue(instrument.uiAutomation.injectInputEvent(event, true)) }
                finally { event.recycle() }
            }
        }
        fun setEditorName(value: String) {
            val field = requireNotNull(findNode { it.className == "android.widget.EditText" })
            assertTrue(field.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, Bundle().apply {
                putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, value)
            }))
        }
        fun revealEditorAction(label: String, attempts: Int = 6) {
            repeat(attempts) {
                if (find(label) != null) return
                val scroll = findNode { it.isScrollable &&
                    AccessibilityNodeInfo.AccessibilityAction.ACTION_SCROLL_FORWARD in it.actionList }
                if (scroll != null) scroll.performAction(AccessibilityNodeInfo.ACTION_SCROLL_FORWARD)
                SystemClock.sleep(250)
            }
            waitFor(label)
        }
        fun mapView(view: View): RouteMapView? {
            if (view is RouteMapView) return view
            if (view is ViewGroup) for (index in 0 until view.childCount) mapView(view.getChildAt(index))?.let { return it }
            return null
        }

        try {
            HttpsURLConnection.setDefaultSSLSocketFactory(tls.socketFactory)
            phone.pair("https://localhost:$port", requireNotNull(code))
            runBlocking { assertEquals(ServerLocationState.Forbidden, loadServerLocationDay(phone, day)) }
            if (expectCalendar) runBlocking {
                assertEquals(ServerLocationState.Forbidden, loadServerLocationMonth(phone, day.withDayOfMonth(1)))
            }
            if (expectSearch) runBlocking {
                assertEquals(ServerLocationState.Forbidden, loadServerPlaceSearch(phone, "pavilion", null, null, null))
            }
            if (args.getString("expectTravelSummary") == "true") runBlocking {
                assertEquals(ServerLocationState.Forbidden, loadTravelSummary(phone, day.minusDays(6), day))
            }
            if (args.getString("expectVisitMap") == "true") runBlocking {
                assertEquals(ServerLocationState.Forbidden, loadVisitMap(phone, day.minusDays(6), day))
            }
            ActivityScenario.launch(RouteMapActivity::class.java).use { scenario ->
                signal("started")
                click(app.getString(R.string.server_location_server_tab))
                waitFor(app.getString(R.string.server_location_forbidden))
                signal("denied")
                val report = runBlocking {
                    withTimeout(20_000) {
                        val expectTripEdit = args.getString("expectManualTripEdit") == "true"
                        var result = loadServerLocationDay(phone, day)
                        while (result == ServerLocationState.Forbidden || result == ServerLocationState.Unavailable ||
                            (expectTripEdit && (result as? ServerLocationState.Data)?.report?.canManageManualTrips == false)) {
                            delay(100)
                            result = loadServerLocationDay(phone, day)
                        }
                        (result as ServerLocationState.Data).report
                    }
                }
                assertEquals("Europe/Amsterdam", report.zone.id)
                fun openSearch(trip: Boolean = false) {
                    if (report.hasTripSearch) click(app.getString(R.string.server_location_search_submit))
                    click(app.getString(if (trip) R.string.server_trip_search else R.string.server_location_search))
                }
                assertTrue(report.intervals.any { it.name == "Fixture meeting point" && it.paths.size == 1 })
                if (args.getString("expectGpxImport") == "true") {
                    val imported = report.intervals.single { it.importedGpx }
                    assertEquals(HistoryKind.PHONE, imported.kind)
                    assertEquals(listOf(2, 1), imported.paths.map { it.size })
                    assertTrue(imported.endMs > imported.startMs)
                }
                assertTrue(report.intervals.any { it.kind == HistoryKind.PHONE })
                if (args.getString("expectManualTrip") == "true") {
                    val trip = report.intervals.single { it.kind == HistoryKind.MANUAL_TRIP }
                    assertEquals("Fixture trip with two pins", trip.name)
                    assertEquals("IN_FERRY", trip.category)
                    assertEquals(listOf(listOf(HistoryCoordinate(43.73, 7.42)), listOf(HistoryCoordinate(43.74, 7.43))), trip.displayPaths)
                    assertTrue(report.hours.any { it.manual })
                }
                if (args.getString("expectManual") == "true") runBlocking {
                    val manual = report.intervals.single { it.kind == HistoryKind.MANUAL_VISIT }
                    val found = (loadServerPlaceSearch(phone, "manual garden", null, null, null)
                        as ServerLocationState.Data).report
                    assertEquals(manual.id, found.visits.single().id)
                    val month = (loadServerLocationMonth(phone, day.withDayOfMonth(1))
                        as ServerLocationState.Data).report
                    assertTrue(month.single { it.day == day.dayOfMonth }.manual)
                }
                if (args.getString("expectActivities") == "true") {
                    assertEquals(2, report.intervals.count { it.kind == HistoryKind.PHONE_STOP && it.paths.size == 1 })
                    assertTrue(report.intervals.any { it.kind == HistoryKind.PHONE_TRIP && it.paths.single().size >= 3 })
                    assertTrue(report.intervals.any { it.kind == HistoryKind.PHONE_TRIP && it.travelEstimate?.mode == "CYCLING" })
                    assertTrue(report.intervals.any { it.kind == HistoryKind.PHONE_GAP && it.paths.isEmpty() })
                }
                click(app.getString(R.string.server_location_reload))
                waitFor("Fixture meeting point")
                if (args.getString("expectGpxImport") == "true") {
                    revealEditorAction(app.getString(R.string.server_location_gpx_track))
                    waitFor(app.getString(R.string.server_location_gpx))
                }
                if (args.getString("expectGeoJsonExport") == "true") {
                    val previous = day.minusDays(1)
                    for (from in listOf(day, previous)) {
                        click(app.getString(R.string.server_location_export_geojson))
                        if (from != day) {
                            click(app.getString(R.string.server_location_search_from))
                            waitFor("CANCEL")
                            if (from.month != day.month) click("Previous month")
                            val dayCell = (1..40).firstNotNullOfOrNull {
                                SystemClock.sleep(100)
                                findNode { node -> node.isClickable && node.text?.toString() == from.dayOfMonth.toString() }
                            } ?: error("The date picker did not offer the previous day.")
                            val cellBounds = Rect().also(dayCell::getBoundsInScreen)
                            tap(cellBounds.exactCenterX(), cellBounds.exactCenterY())
                            click("OK")
                        }
                        click(app.getString(R.string.route_export_choose_file))
                        waitFor("Show roots")
                        click("Show roots")
                        val downloads = (1..40).firstNotNullOfOrNull {
                            SystemClock.sleep(100)
                            findNode { node -> node.text?.toString() == "Downloads" && node.viewIdResourceName == "android:id/title" }
                        } ?: error("The document chooser did not offer the Downloads root.")
                        val bounds = Rect().also(downloads::getBoundsInScreen)
                        tap(bounds.exactCenterX(), bounds.exactCenterY())
                        val name = "lifeline-test-location-${SystemClock.elapsedRealtime()}.geojson"
                        waitFor(if (from == day) "lifeline-locations-$day.geojson" else "lifeline-locations-$from--$day.geojson")
                        setEditorName(name)
                        click("SAVE")
                        waitFor(app.getString(R.string.server_location_export_saved))
                        val document = "/sdcard/Download/$name"
                        val export = try {
                            val fd = instrument.uiAutomation.executeShellCommand("cat $document")
                            ParcelFileDescriptor.AutoCloseInputStream(fd).bufferedReader().use { JSONObject(it.readText()) }
                        } finally {
                            instrument.uiAutomation.executeShellCommand("rm -f $document").close()
                        }
                        val features = export.getJSONArray("features")
                        val exported = List(features.length(), features::getJSONObject)
                        assertTrue(exported.any { it.getJSONObject("properties").optString("name") == "Fixture meeting point" })
                        val track = exported.single { it.getJSONObject("properties").getString("origin") == "gpx" }
                        val properties = track.getJSONObject("properties")
                        assertEquals(3, properties.getJSONArray("observations").length())
                        assertEquals("GeometryCollection", track.getJSONObject("geometry").getString("type"))
                        if (from == day) assertEquals(day.toString(), export.getString("day"))
                        else {
                            assertEquals(from.toString(), export.getString("from"))
                            assertEquals(day.toString(), export.getString("to"))
                            assertEquals("[\"$day\"]", properties.getJSONArray("calendarDays").toString())
                            assertEquals(0, export.getJSONArray("truncatedDays").length())
                            assertTrue(exported.any {
                                it.getJSONObject("properties").getJSONArray("calendarDays").getString(0) == from.toString()
                            })
                        }
                        click(app.getString(R.string.map_done))
                    }
                }
                if (args.getString("expectHours") == "true") {
                    val elapsed = Duration.between(day.atStartOfDay(report.zone), day.plusDays(1).atStartOfDay(report.zone))
                    assertEquals(elapsed.toMinutes(), report.hours.sumOf { (it.endMs - it.startMs) / 60_000L })
                    assertTrue(report.hours.any { it.google })
                    assertTrue(report.hours.any { it.phone })
                    click(app.getString(R.string.server_location_hours))
                    waitFor(app.getString(R.string.server_location_hours_detail))
                    waitFor(app.getString(R.string.server_location_calendar_empty))
                    click(app.getString(R.string.map_done))
                }
                if (expectedOfflineMapHash != null) {
                    click(app.getString(R.string.map_region))
                    waitFor(args.getString("offlineMapName") ?: "Fixture Monaco")
                    assertNull(find(app.getString(R.string.map_remove)))
                    click(app.getString(R.string.map_download_server))
                    waitFor(app.getString(R.string.map_remove), 180_000)
                    val installed = java.io.File(app.filesDir, "region.map")
                    val digest = java.security.MessageDigest.getInstance("SHA-256")
                    installed.inputStream().use { input ->
                        val buffer = ByteArray(128 * 1024)
                        while (true) {
                            val bytes = input.read(buffer)
                            if (bytes < 0) break
                            digest.update(buffer, 0, bytes)
                        }
                    }
                    val hash = digest.digest().joinToString("") { "%02x".format(it) }
                    assertEquals(expectedOfflineMapHash, hash)
                    click(app.getString(R.string.map_done))
                }
                if (expectCalendar) {
                    val format = DateTimeFormatter.ofLocalizedDate(FormatStyle.FULL)
                    val previous = day.minusDays(1)
                    val google = app.getString(R.string.server_location_google)
                    click(app.getString(R.string.server_location_calendar))
                    if (previous.month != day.month) click(app.getString(R.string.server_location_calendar_previous))
                    click("${previous.format(format)}, $google")
                    waitFor("Fixture riverside pavilion")
                    click(app.getString(R.string.server_location_calendar))
                    if (previous.month != day.month) click(app.getString(R.string.server_location_calendar_next))
                    click("${day.format(format)}, $google, ${app.getString(R.string.server_location_calendar_phone)}")
                    waitFor("Fixture meeting point")
                }
                scenario.onActivity { activity ->
                    val map = requireNotNull(mapView(activity.window.decorView))
                    assertTrue(map.isShown && map.height > 0)
                    val shapes = (map.layerManager.layers.get(map.layerManager.layers.size() - 1) as GroupLayer).layers
                    assertTrue(shapes.any { it is FixedPixelCircle })
                    assertTrue(shapes.any { it is Polyline })
                    if (args.getString("expectActivities") == "true")
                        assertTrue(shapes.count { it is FixedPixelCircle } >= 3)
                }
                if (args.getString("expectManualEdit") == "true") {
                    val title = "Fixture Android manual stop"
                    if (report.canManageManualTrips) click(app.getString(R.string.server_location_manual_choose_kind))
                    click(app.getString(R.string.server_location_manual_add))
                    waitFor(app.getString(R.string.server_location_search_name))
                    setEditorName(title)
                    click(app.getString(R.string.server_location_manual_pick_pin))
                    waitFor(app.getString(R.string.server_location_map))
                    click(app.getString(R.string.server_location_save_position))
                    click(app.getString(R.string.server_location_manual_save))
                    waitFor("$title ·")
                    click(app.getString(R.string.server_location_manual_edit))
                    waitFor(app.getString(R.string.server_location_search_name))
                    setEditorName("$title revised")
                    click(app.getString(R.string.server_location_manual_save))
                    waitFor("$title revised ·")
                    click(app.getString(R.string.server_location_manual_edit))
                    click(app.getString(R.string.server_location_manual_erase))
                    waitFor(app.getString(R.string.server_location_manual_erase_confirm))
                    click(app.getString(R.string.server_location_manual_erase_now))
                    waitFor("Fixture meeting point")
                    runBlocking {
                        val reloaded = loadServerLocationDay(phone, day) as ServerLocationState.Data
                        assertTrue(reloaded.report.intervals.none { it.name?.startsWith(title) == true })
                    }
                }
                if (args.getString("expectManualTripEdit") == "true") {
                    val title = "Fixture ride entered on Android"
                    assertTrue(report.canManageManualTrips)
                    click(app.getString(R.string.server_location_manual_choose_kind))
                    click(app.getString(R.string.server_location_manual_trip_add))
                    waitFor(app.getString(R.string.server_location_manual_trip_name))
                    setEditorName(title)
                    val unspecified = app.getString(R.string.server_location_manual_trip_mode_unspecified)
                    revealEditorAction(unspecified)
                    click(unspecified)
                    click(app.getString(R.string.travel_cycle))
                    val startPin = app.getString(R.string.server_location_manual_trip_pick_start)
                    revealEditorAction(startPin)
                    click(startPin)
                    waitFor(app.getString(R.string.server_location_map))
                    click(app.getString(R.string.server_location_save_position))
                    val endPin = app.getString(R.string.server_location_manual_trip_pick_end)
                    revealEditorAction(endPin)
                    click(endPin)
                    val bounds = Rect().also(waitFor(app.getString(R.string.server_location_map))::getBoundsInScreen)
                    val pan = instrument.uiAutomation.executeShellCommand(
                        "input swipe ${bounds.centerX()} ${bounds.centerY()} ${bounds.centerX() - bounds.width() / 4} ${bounds.centerY()} 500",
                    )
                    ParcelFileDescriptor.AutoCloseInputStream(pan).use { it.readBytes() }
                    click(app.getString(R.string.server_location_save_position))
                    click(app.getString(R.string.server_location_manual_trip_save))
                    waitFor("$title ·")
                    val added = runBlocking {
                        (loadServerLocationDay(phone, day) as ServerLocationState.Data).report.intervals.single { it.name == title }
                    }
                    assertEquals(HistoryKind.MANUAL_TRIP, added.kind)
                    assertEquals("CYCLING", added.category)
                    assertEquals(2, added.displayPaths.flatten().distinct().size)
                    click(app.getString(R.string.server_location_manual_trip_edit))
                    waitFor(app.getString(R.string.server_location_manual_trip_name))
                    setEditorName("$title revised")
                    click(app.getString(R.string.server_location_manual_trip_save))
                    waitFor("$title revised ·")
                    click(app.getString(R.string.server_location_manual_trip_edit))
                    val erase = app.getString(R.string.server_location_manual_trip_erase)
                    revealEditorAction(erase)
                    click(erase)
                    waitFor(app.getString(R.string.server_location_manual_trip_erase_confirm))
                    click(app.getString(R.string.server_location_manual_erase_now))
                    waitFor("Fixture meeting point")
                    runBlocking {
                        val reloaded = loadServerLocationDay(phone, day) as ServerLocationState.Data
                        assertTrue(reloaded.report.intervals.none { it.id == added.id })
                    }
                }
                if (args.getString("expectClockDetails") == "true") {
                    val elapsed = app.getString(R.string.server_location_duration_hours, 1) + " " +
                        app.getString(R.string.duration_minutes, 5)
                    waitFor(app.getString(R.string.server_location_stay_duration, elapsed))
                    waitFor(app.getString(R.string.server_location_google_source_times, "").trim())
                }
                click("Fixture meeting point")
                if (args.getString("expectActivities") == "true") {
                    val cycle = app.getString(R.string.travel_cycle)
                    val trip = report.intervals.single { it.kind == HistoryKind.PHONE_TRIP && it.travelEstimate?.mode == "CYCLING" }
                    click(app.getString(R.string.server_location_fit))
                    instrument.waitForIdleSync()
                    lateinit var tap: Pair<Float, Float>
                    scenario.onActivity { activity ->
                        val map = requireNotNull(mapView(activity.window.decorView))
                        val point = trip.displayPaths.single()[1]
                        val pixel = requireNotNull(map.mapViewProjection.toPixels(LatLong(point.latitude, point.longitude)))
                        assertTrue(pixel.x in 0.0..map.width.toDouble() && pixel.y in 0.0..map.height.toDouble())
                        val origin = IntArray(2).also(map::getLocationOnScreen)
                        tap = (pixel.x + origin[0]).toFloat() to (pixel.y + origin[1]).toFloat()
                    }
                    tap(tap.first, tap.second)
                    waitFor("$cycle ·")
                    val minutes = (trip.displayEnd - trip.displayStart) / 60_000
                    waitFor(app.getString(R.string.server_location_track_duration, app.getString(R.string.duration_minutes, minutes)))
                    click(app.getString(R.string.server_location_travel_estimate))
                    waitFor("· $cycle")
                    click(app.getString(R.string.map_done))
                }
                if (expectSearch) {
                    openSearch()
                    waitFor(app.getString(R.string.server_location_search_name))
                    val searchField = requireNotNull(findNode { it.className == "android.widget.EditText" })
                    assertTrue(searchField.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, Bundle().apply {
                        putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, "RIVERSIDE pavilion")
                    }))
                    click(app.getString(R.string.server_location_search_submit))
                    click("Fixture riverside pavilion")
                    waitFor("Fixture riverside pavilion ·")
                    scenario.onActivity { activity ->
                        assertTrue(requireNotNull(mapView(activity.window.decorView)).isShown)
                    }
                    if (expectNames) {
                        click(app.getString(R.string.server_location_name_visit))
                        waitFor(app.getString(R.string.server_location_search_name))
                        val name = requireNotNull(findNode { it.className == "android.widget.EditText" })
                        assertTrue(name.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, Bundle().apply {
                            putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, "Fixture native alias")
                        }))
                        if (expectReuse) click(app.getString(R.string.server_location_reuse_visit_name))
                        click(app.getString(R.string.server_location_name_save))
                        waitFor("Fixture native alias ·")
                        if (expectReuse) runBlocking {
                            val recurring = loadServerLocationDay(phone, day) as ServerLocationState.Data
                            assertTrue(recurring.report.intervals.any { it.reusedName == "Fixture native alias" })
                        }
                    }
                    if (expectCorrections) {
                        click(app.getString(R.string.server_location_edit_times))
                        waitFor(app.getString(R.string.server_location_arrival_time))
                        click(app.getString(R.string.server_location_correction_save))
                        waitFor(app.getString(R.string.server_location_corrected))
                        click(app.getString(R.string.server_location_edit_position))
                        waitFor(app.getString(R.string.server_location_position_guide))
                        instrument.waitForIdleSync()
                        val bounds = Rect().also { waitFor(app.getString(R.string.server_location_map)).getBoundsInScreen(it) }
                        assertTrue(bounds.width() > 0 && bounds.height() > 0)
                        val down = SystemClock.uptimeMillis()
                        fun move(action: Int, x: Float) {
                            val event = MotionEvent.obtain(down, SystemClock.uptimeMillis(), action, x, bounds.exactCenterY(), 0)
                            event.source = InputDevice.SOURCE_TOUCHSCREEN
                            try { assertTrue(instrument.uiAutomation.injectInputEvent(event, true)) }
                            finally { event.recycle() }
                        }
                        val x = bounds.exactCenterX()
                        val step = bounds.width() / 24f
                        move(MotionEvent.ACTION_DOWN, x)
                        for (i in 1..6) {
                            SystemClock.sleep(24)
                            move(MotionEvent.ACTION_MOVE, x - step * i)
                        }
                        move(MotionEvent.ACTION_UP, x - step * 6)
                        instrument.waitForIdleSync()
                        click(app.getString(R.string.server_location_save_position))
                        waitFor(app.getString(R.string.server_location_original_position, 43.74, 7.43))
                        click(app.getString(R.string.server_location_bus))
                        waitFor(app.getString(R.string.server_location_bus) + " ·")
                        click(app.getString(R.string.server_location_edit_mode))
                        click(app.getString(R.string.server_location_bus))
                        click(app.getString(R.string.travel_train))
                        click(app.getString(R.string.server_location_correction_save))
                        waitFor(app.getString(R.string.travel_train) + " ·")
                    }
                }
                if (args.getString("expectTripSearch") == "true") {
                    assertTrue(report.hasTripSearch)
                    openSearch(trip = true)
                    waitFor(app.getString(R.string.server_trip_search_name))
                    setEditorName("two pins")
                    click(app.getString(R.string.server_trip_search_all_modes))
                    click(app.getString(R.string.server_location_ferry))
                    click(app.getString(R.string.server_location_search_submit))
                    click("Fixture trip with two pins")
                    waitFor("Fixture trip with two pins ·")
                    assertNull(find(app.getString(R.string.server_trip_search_name)))
                }
                if (args.getString("expectVisitMap") == "true") {
                    assertTrue(report.hasVisitMap)
                    val previous = day.minusDays(1)
                    val periodVisit = "Fixture native period earlier"
                    val map = runBlocking {
                        (loadVisitMap(phone, day.minusDays(6), day) as ServerLocationState.Data).report
                    }
                    val earlier = map.pins.flatMap { it.visits }.single { it.name == periodVisit }
                    assertEquals(previous, earlier.day)
                    click(app.getString(R.string.server_location_search_submit))
                    click(app.getString(R.string.server_visit_map))
                    waitFor(app.getString(R.string.server_visit_map_pins))
                    click(periodVisit)
                    waitFor(app.getString(R.string.server_visit_map_choose_pin))
                    click(periodVisit)
                    waitFor(previous.format(DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM)))
                    waitFor("$periodVisit ·")
                    assertNull(find(app.getString(R.string.server_visit_map_pins)))
                }
                if (args.getString("expectTravelSummary") == "true") {
                    assertTrue(report.hasTravelSummary)
                    val previous = day.minusDays(1)
                    val summary = runBlocking {
                        (loadTravelSummary(phone, day.minusDays(6), day) as ServerLocationState.Data).report
                    }
                    assertEquals(TravelDuration(30 * 60_000L, 0), summary.days.last().modes["IN_FERRY"])
                    assertEquals(TravelDuration(25 * 60_000L, 0), summary.days.first { it.day == previous }.modes["IN_TRAIN"])
                    click(app.getString(R.string.server_location_search_submit))
                    click(app.getString(R.string.server_travel_summary))
                    click(app.getString(R.string.travel_walk))
                    click(app.getString(R.string.travel_train))
                    waitFor(app.getString(R.string.server_travel_summary_weekdays))
                    val duration = app.getString(R.string.server_travel_summary_duration, app.getString(R.string.duration_minutes, 25))
                    revealEditorAction(duration)
                    val caption = DateTimeFormatter.ofPattern("EEE d MMM", Locale.forLanguageTag("nl")).format(previous)
                    click(caption)
                    waitFor(previous.format(DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM)))
                }
                if (expectLongSearch) {
                    val place = "Fixture island return"
                    openSearch()
                    waitFor(app.getString(R.string.server_location_search_name))
                    val field = requireNotNull(findNode { it.className == "android.widget.EditText" })
                    assertTrue(field.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, Bundle().apply {
                        putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, "ISLAND return")
                    }))
                    click(app.getString(R.string.server_location_search_submit))
                    waitFor(app.getString(R.string.server_location_search_partial))
                    click(app.getString(R.string.server_location_search_continue))
                    click(place)
                    waitFor("$place ·")
                    val returnDay = LocalDate.of(2000, 6, 5)
                    waitFor(returnDay.format(DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM)))
                    runBlocking {
                        val opened = loadServerLocationDay(phone, returnDay) as ServerLocationState.Data
                        assertTrue(opened.report.intervals.any { it.kind == HistoryKind.PHONE_STOP && it.reusedName == place })
                    }
                    if (args.getString("expectSavedPlaces") == "true") {
                        assertTrue(report.hasSavedPlaces)
                        openSearch()
                        click(app.getString(R.string.server_location_saved_places))
                        click(place)
                        val saved = runBlocking {
                            (loadServerSavedPlaces(phone) as ServerLocationState.Data).report.single { it.name == place }
                        }
                        val visits = runBlocking {
                            (loadServerPlaceSearch(phone, null, returnDay, returnDay, null, savedPlace = saved.id)
                                as ServerLocationState.Data).report.visits
                        }
                        assertTrue(visits.any { it.name == place && it.day == returnDay })
                        if (args.getString("expectSavedPlaceSummary") == "true") {
                            assertTrue(report.hasSavedPlaceSummary)
                            click(app.getString(R.string.server_location_place_summary))
                            waitFor(app.getString(R.string.server_location_place_summary_days, 1))
                            val period = runBlocking {
                                (loadSavedPlaceSummary(phone, saved.id, returnDay.minusDays(6), returnDay)
                                    as ServerLocationState.Data).report
                            }
                            assertTrue(period.days.last().estimated)
                            val caption = DateTimeFormatter.ofPattern("EEE d MMM", Locale.forLanguageTag("nl")).format(returnDay)
                            revealEditorAction(caption)
                            if (args.getString("expectSavedPlaceRhythm") == "true") {
                                val departure = requireNotNull(period.days.last().firstDeparture)
                                assertTrue(departure.estimated)
                                assertEquals(120_000L, departure.toMs - departure.fromMs)
                                val monday = period.weekdays.single { it.isoDay == 1 }
                                assertEquals(1, monday.departure.estimatedDays)
                                assertNull(monday.departure.medianMinute)
                                click(app.getString(R.string.server_location_rhythm_tab))
                                waitFor(app.getString(R.string.server_location_rhythm_weekdays))
                                val window = app.getString(R.string.server_location_rhythm_estimate, "15:06 UTC+02:00 – 15:08 UTC+02:00")
                                revealEditorAction(window, attempts = 12)
                                click(window)
                            } else click(caption)
                            waitFor("$place ·")
                            openSearch()
                            click(app.getString(R.string.server_location_saved_places))
                            click(place)
                        }
                        click(app.getString(R.string.server_location_saved_place_origin))
                        waitFor(saved.day.format(DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM)))
                        waitFor("$place ·")
                        if (args.getString("expectSavedPlaceRadius") == "true") {
                            assertTrue(report.hasSavedPlaceRadius)
                            assertEquals(100, saved.radiusMeters)
                            click(app.getString(R.string.server_location_name_visit))
                            waitFor(app.getString(R.string.server_location_saved_place_radius_input))
                            val radius = requireNotNull(findNode { it.isEditable && it.text?.contains("100") == true })
                            assertTrue(radius.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, Bundle().apply {
                                putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, "250")
                            }))
                            waitFor("250")
                            instrument.waitForIdleSync()
                            click(app.getString(R.string.server_location_name_save))
                            runBlocking {
                                withTimeout(12_000) {
                                    while ((loadServerSavedPlaces(phone) as ServerLocationState.Data)
                                            .report.single { it.id == saved.id }.radiusMeters != 250) delay(100)
                                }
                            }
                        }
                    }
                }
                if (args.getString("expectOsmPlaceSuggestion") == "true") {
                    val fixtureDay = LocalDate.of(2000, 9, 10)
                    val original = HistoryCoordinate(43.73107, 7.42518)
                    val initialReport = (runBlocking { loadServerLocationDay(phone, fixtureDay) } as ServerLocationState.Data).report
                    assertTrue(initialReport.canSaveVisitNameWithPosition)
                    val visit = initialReport.intervals.single { it.name == "Fixture OSM reference visit" }
                    assertEquals(original, visit.paths.single().single())
                    val candidates = runBlocking { findOfflineOsmPlaces(java.io.File(app.filesDir, "region.map"), original) }
                    assertTrue(candidates.size in 1..5 && candidates.all { it.distanceMeters in 0.0..150.0 })
                    assertEquals(candidates.sortedBy { it.distanceMeters }, candidates)
                    val suggestion = candidates.single { it.name == "La Terrasse" }
                    openSearch()
                    waitFor(app.getString(R.string.server_location_search_name))
                    setEditorName("OSM reference")
                    click(app.getString(R.string.server_location_search_submit))
                    click("Fixture OSM reference visit")
                    waitFor("Fixture OSM reference visit ·")
                    click(app.getString(R.string.server_location_edit_position))
                    val nearest = candidates.first()
                    val firstSuggestion = app.getString(R.string.server_location_osm_nearest,
                        nearest.name, nearest.distanceMeters.roundToInt())
                    revealEditorAction(firstSuggestion)
                    val beforeSelection = (runBlocking { loadServerLocationDay(phone, fixtureDay) }
                        as ServerLocationState.Data).report
                    assertNull(beforeSelection.intervals.single { it.visitId == visit.visitId }.visitName)
                    if (nearest == suggestion) {
                        click(firstSuggestion)
                    } else {
                        val all = app.getString(R.string.server_location_osm_all)
                        revealEditorAction(all)
                        click(all)
                        revealEditorAction(suggestion.name)
                        click(suggestion.name)
                    }
                    waitFor(app.getString(R.string.server_location_osm_preview, suggestion.name))
                    val before = (runBlocking { loadServerLocationDay(phone, fixtureDay) } as ServerLocationState.Data).report
                    assertNull(before.intervals.single { it.visitId == visit.visitId }.visitName)
                    click(app.getString(R.string.server_location_osm_use_name))
                    instrument.waitForIdleSync()
                    click(app.getString(R.string.server_location_save_position))
                    waitFor(suggestion.name + " ·")
                    val corrected = (runBlocking { loadServerLocationDay(phone, fixtureDay) } as ServerLocationState.Data)
                        .report.intervals.single { it.visitId == visit.visitId }
                    assertEquals(original, corrected.paths.single().single())
                    assertEquals(suggestion.name, corrected.name)
                    assertEquals(suggestion.position, corrected.visitName?.position)

                    if (args.getString("expectNearbyOsmPlace") == "true") {
                        val unnamed = initialReport.intervals.single { it.kind == HistoryKind.VISIT && it.name == null }
                        val hint = app.getString(R.string.server_location_osm_nearby_visit,
                            nearest.name, nearest.distanceMeters.roundToInt())
                        fun reloadWithPositionGrant(enabled: Boolean) {
                            runBlocking {
                                withTimeout(20_000) {
                                    while ((loadServerLocationDay(phone, fixtureDay) as? ServerLocationState.Data)
                                            ?.report?.canEditVisitPosition != enabled) delay(100)
                                }
                            }
                            click(app.getString(R.string.server_location_reload))
                            val title = app.getString(R.string.server_location_visit)
                            val positionAction = app.getString(R.string.server_location_edit_position)
                            val deadline = SystemClock.uptimeMillis() + 15_000
                            while (SystemClock.uptimeMillis() < deadline) {
                                val card = findNode { it.text?.toString() == title }
                                if (card != null && (find(positionAction) != null) == enabled) {
                                    val bounds = Rect().also(card::getBoundsInScreen)
                                    tap(bounds.exactCenterX(), bounds.exactCenterY())
                                    return
                                }
                                SystemClock.sleep(100)
                            }
                            error("The timeline did not reload with the expected correction permission.")
                        }
                        signal("nearbyOsmReadOnly")
                        reloadWithPositionGrant(false)
                        assertFalse(generateSequence(waitFor(hint)) { it.parent }.any { it.isClickable })
                        signal("nearbyOsmCorrection")
                        reloadWithPositionGrant(true)
                        click(hint)
                        waitFor(app.getString(R.string.server_location_osm_preview, nearest.name))
                        val unchanged = (runBlocking { loadServerLocationDay(phone, fixtureDay) } as ServerLocationState.Data)
                            .report.intervals.single { it.visitId == unnamed.visitId }
                        assertNull(unchanged.visitName)
                        click(app.getString(R.string.server_location_osm_use_name))
                        click(app.getString(R.string.server_location_save_position))
                        waitFor(nearest.name + " ·")
                        val named = (runBlocking { loadServerLocationDay(phone, fixtureDay) } as ServerLocationState.Data)
                            .report.intervals.single { it.visitId == unnamed.visitId }
                        assertEquals(original, named.paths.single().single())
                        assertEquals(nearest.name, named.name)
                        assertEquals(nearest.position, named.visitName?.position)
                    }

                    if (initialReport.canManageManualTrips) click(app.getString(R.string.server_location_manual_choose_kind))
                    click(app.getString(R.string.server_location_manual_add))
                    val pick = app.getString(R.string.server_location_manual_pick_pin)
                    revealEditorAction(pick)
                    click(pick)
                    val lookup = app.getString(R.string.server_location_osm_search)
                    revealEditorAction(lookup)
                    click(lookup)
                    waitFor(app.getString(R.string.server_location_osm_manual_guide))
                    revealEditorAction(suggestion.name)
                    click(suggestion.name)
                    waitFor(suggestion.name)
                    waitFor(app.getString(R.string.server_location_manual_pin, suggestion.position.latitude, suggestion.position.longitude))
                    val draft = (runBlocking { loadServerLocationDay(phone, fixtureDay) } as ServerLocationState.Data).report
                    assertTrue(draft.intervals.none { it.manualVersion != null })
                    val manualName = "Fixture manual OSM visit"
                    setEditorName(manualName)
                    click(app.getString(R.string.server_location_manual_save))
                    waitFor("$manualName ·")
                    val added = (runBlocking { loadServerLocationDay(phone, fixtureDay) } as ServerLocationState.Data)
                        .report.intervals.single { it.name == manualName }
                    assertNotNull(added.manualVersion)
                    assertEquals(suggestion.position, added.paths.single().single())
                }
                if (args.getString("expectGoogleImport") == "true") {
                    val export = "lifeline-test-timeline.json"
                    val importedDay = LocalDate.of(2001, 8, 20)
                    val name = "Fixture imported Android garden"
                    click(app.getString(R.string.google_import_action))
                    click(app.getString(R.string.google_import_select))
                    waitFor("Show roots")
                    SystemClock.sleep(900)
                    if (find(export) == null) {
                        click("Show roots")
                        val downloads = (1..40).firstNotNullOfOrNull {
                            SystemClock.sleep(100)
                            findNode { node -> node.text?.toString() == "Downloads" && node.viewIdResourceName == "android:id/title" }
                        } ?: error("The document chooser did not offer the Downloads root.")
                        val bounds = Rect().also(downloads::getBoundsInScreen)
                        tap(bounds.exactCenterX(), bounds.exactCenterY())
                    }
                    waitFor(export)
                    signal("pick-google-file")
                    waitFor(app.getString(R.string.google_import_title), 30_000)
                    waitFor(export)
                    click(app.getString(R.string.google_import_preview))
                    waitFor(app.getString(R.string.google_import_new, 1))
                    click(app.getString(R.string.google_coverage_summary, 1, 1))
                    waitFor(app.getString(R.string.google_coverage_year, "2001", 1, 1, 0, 0))
                    if (args.getString("expectGoogleConflicts") == "true") {
                        click(app.getString(R.string.google_coverage_summary, 1, 1))
                        click(app.getString(R.string.google_review_conflicts))
                        waitFor("Fixture recorded Android stop")
                        waitFor("Fixture alternative Android stop")
                        click(app.getString(R.string.map_done))
                        click(app.getString(R.string.google_include_conflicts))
                        waitFor(app.getString(R.string.google_import_new, 2))
                        click(app.getString(R.string.google_include_conflicts))
                        waitFor(app.getString(R.string.google_import_new, 1))
                    }
                    runBlocking {
                        val before = loadServerLocationDay(phone, importedDay) as ServerLocationState.Data
                        assertTrue(before.report.intervals.none { it.name == name })
                    }
                    click(app.getString(R.string.google_import_confirm))
                    waitFor(app.getString(R.string.google_import_saved, 1))
                    if (args.getString("expectGoogleConflicts") == "true")
                        waitFor(app.getString(R.string.google_conflicts_skipped, 1))
                    click(app.getString(R.string.google_import_open_day))
                    waitFor(importedDay.format(DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM)))
                    waitFor(name)
                    if (args.getString("expectRecordedDayNavigation") == "true") {
                        val older = LocalDate.of(2000, 6, 30)
                        val format = DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM)
                        click(app.getString(R.string.server_location_calendar))
                        click(app.getString(R.string.server_location_previous_recorded_day, older.format(format)))
                        waitFor(older.format(format))
                        waitFor(app.getString(R.string.server_location_map))
                        click(app.getString(R.string.server_location_calendar))
                        click(app.getString(R.string.server_location_next_recorded_day, importedDay.format(format)))
                        waitFor(importedDay.format(format))
                        waitFor(name)
                    }
                    if (args.getString("expectNearbySearch") == "true") {
                        click(name)
                        openSearch()
                        click(app.getString(R.string.server_location_search_near_pin))
                        click(app.getString(R.string.server_location_search_submit))
                        click("Fixture recorded Android stop")
                        waitFor("Fixture recorded Android stop ·")
                    }
                    if (args.getString("expectFreeMapSearch") == "true") {
                        openSearch()
                        click(app.getString(R.string.server_location_search_pick_on_map))
                        click(app.getString(R.string.server_location_search_use_map_point))
                        waitFor(app.getString(R.string.server_location_search_near_map_point))
                        click(app.getString(R.string.server_location_search_radius,
                            app.getString(R.string.server_location_search_radius_100)))
                        click(app.getString(R.string.server_location_search_radius_500))
                        click(app.getString(R.string.server_location_search_submit))
                        click("Fixture recorded Android stop")
                        waitFor("Fixture recorded Android stop ·")
                    }
                    if (args.getString("expectGoogleErasure") == "true") {
                        assertNull(find(app.getString(R.string.server_location_erase_google_record)))
                        signal("authorize-google-erase")
                        runBlocking {
                            withTimeout(12_000) {
                                while ((loadServerLocationDay(phone, importedDay) as? ServerLocationState.Data)?.report
                                        ?.canEraseGoogleRecords != true) delay(100)
                            }
                        }
                        click(app.getString(R.string.server_location_reload))
                        click(app.getString(R.string.server_location_erase_google_record))
                        waitFor(app.getString(R.string.server_location_confirm_erase_google_record, "Fixture recorded Android stop"))
                        click(app.getString(R.string.server_location_google_erase_confirm))
                        waitFor(name)
                        runBlocking {
                            withTimeout(12_000) {
                                while ((loadServerLocationDay(phone, importedDay) as ServerLocationState.Data).report.intervals
                                        .any { it.name == "Fixture recorded Android stop" }) delay(100)
                            }
                        }
                    }
                }
                if (args.getString("expectVisitMatches") == "true") {
                    val group = report.timelineGroups().single { it.size == 2 && it.any { item -> item.kind == HistoryKind.VISIT } }
                    val name = "Fixture paired import"
                    assertEquals(name, group.single { it.kind == HistoryKind.VISIT }.name)
                    assertNull(group.single { it.kind == HistoryKind.PHONE_STOP }.googleRecordId)
                    openSearch()
                    waitFor(app.getString(R.string.server_location_search_name))
                    setEditorName("paired import")
                    click(app.getString(R.string.server_location_search_submit))
                    click(name)
                    waitFor("$name ·")
                    val otherSource = app.getString(R.string.server_location_other_source)
                    click(otherSource)
                    waitFor(app.getString(R.string.server_location_visit) + " ·")
                    click(otherSource)
                    waitFor("$name ·")
                }
                if (args.getString("expectTripMatches") == "true") {
                    val group = report.timelineGroups().single { it.size == 2 && it.any { item -> item.kind == HistoryKind.TRIP } }
                    assertEquals("IN_TRAM", group.single { it.kind == HistoryKind.TRIP }.category)
                    assertEquals("CYCLING", group.single { it.kind == HistoryKind.PHONE_TRIP }.travelEstimate?.mode)
                    val tram = app.getString(R.string.server_location_tram)
                    val cycle = app.getString(R.string.travel_cycle)
                    openSearch(trip = true)
                    click(app.getString(R.string.server_trip_search_all_modes))
                    click(tram)
                    click(app.getString(R.string.server_location_search_submit))
                    click(app.getString(R.string.server_location_google))
                    waitFor("$tram ·")
                    val otherSource = app.getString(R.string.server_location_other_source)
                    click(otherSource)
                    waitFor("$cycle ·")
                    click(otherSource)
                    waitFor("$tram ·")
                }
                if (args.getString("expectOfflineLocation") == "true") {
                    val offlineDays = OfflineLocationDays(app, phone)
                    val dialog = app.getString(R.string.server_location_offline_days)
                    val banner = app.getString(R.string.server_location_offline_view, "QA time").substringBefore("QA time")
                    fun saveCurrentDay() {
                        click(dialog)
                        click(app.getString(R.string.server_location_offline_save))
                        waitFor(app.getString(R.string.server_location_offline_saved))
                        click(app.getString(R.string.map_done))
                    }
                    saveCurrentDay()
                    signal("offlineSaved")
                    waitFor(banner, 30_000)
                    scenario.recreate()
                    waitFor(banner, 30_000)
                    val restored = requireNotNull(offlineDays.read(day))
                    assertTrue(restored.intervals.any { it.name == "Fixture paired import" })
                    assertFalse(restored.canEraseGoogleRecords || restored.canEditVisitNames)
                    signal("offlineVisible")
                    runBlocking {
                        withTimeout(30_000) {
                            while (offlineDays.days().isNotEmpty()) delay(100)
                        }
                    }
                    assertNull(find(banner))
                    assertNull(offlineDays.read(day))
                    val fresh = (runBlocking { loadServerLocationDay(phone, day) } as ServerLocationState.Data).report
                    assertTrue(fresh.intervals.none { it.name == "Fixture paired import" })
                    saveCurrentDay()
                }
                signal("visible")
                runBlocking {
                    withTimeout(20_000) {
                        while (loadServerLocationDay(phone, day) is ServerLocationState.Data) delay(100)
                    }
                }
                click(app.getString(R.string.server_location_reload))
                waitFor(app.getString(R.string.server_location_forbidden))
                if (args.getString("expectOfflineLocation") == "true")
                    assertTrue(OfflineLocationDays(app, phone).days().isEmpty())
                assertNull(find("Fixture meeting point"))
                if (args.getString("expectGeoJsonExport") == "true") runBlocking {
                    val result = loadServerLocationPeriod(phone, day.minusDays(1), day) { _, _ ->
                        error("A phone with revoked access received location data.")
                    }
                    assertEquals(ServerLocationState.Forbidden, result)
                }
                if (expectCalendar) runBlocking {
                    assertEquals(ServerLocationState.Forbidden, loadServerLocationMonth(phone, day.withDayOfMonth(1)))
                }
                if (expectSearch) runBlocking {
                    assertEquals(ServerLocationState.Forbidden, loadServerPlaceSearch(phone, "pavilion", null, null, null))
                }
            }
        } finally {
            HttpsURLConnection.setDefaultSSLSocketFactory(original)
        }
    }
}
