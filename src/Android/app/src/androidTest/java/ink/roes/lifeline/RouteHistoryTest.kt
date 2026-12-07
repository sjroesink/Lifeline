package ink.roes.lifeline

import android.location.Location
import androidx.room.Room
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import java.io.ByteArrayOutputStream
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import javax.xml.parsers.DocumentBuilderFactory
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.serialization.json.Json
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class RouteHistoryTest {
    @Test
    fun localGpxKeepsRepeatedHourTimestampsAndSeparatesErasedOrSimulatedFixes() = runBlocking {
        val app = InstrumentationRegistry.getInstrumentation().targetContext
        val db = Room.inMemoryDatabaseBuilder(app, JournalDatabase::class.java).build()
        try {
            val routes = db.routes()
            val zone = ZoneId.of("Europe/Amsterdam")
            val day = LocalDate.of(2024, 10, 27)
            val start = day.atStartOfDay(zone).toInstant().toEpochMilli()
            val end = day.plusDays(1).atStartOfDay(zone).toInstant().toEpochMilli()
            routes.begin(RouteSession("a", 1, start, zone.id, profile = "MOVING", intervalSeconds = 30))
            routes.begin(RouteSession("b", 1, start, zone.id, profile = "MOVING", intervalSeconds = 30))
            fun add(id: String, at: Long, elapsed: Long, longitude: Double, session: String = "a", mock: Boolean = false) {
                routes.record(RoutePoint(id, session, at, at, elapsed * 1_000_000L, 0.00000001, longitude, 5f,
                    "test", true, "MOVING", 30, false, zone.id, mock))
            }
            val first = Instant.parse("2024-10-27T00:15:00Z").toEpochMilli()
            add("out-of-range-before", start - 1, 0, 3.0)
            add("first", first, 100000, 180.0)
            add("continuous", first + 10000, 110000, 179.99)
            add("simulated", first + 20000, 120000, 7.0, mock = true)
            add("after-simulation", first + 30000, 130000, 8.0)
            add("erased", first + 40000, 140000, 9.0)
            add("after-erasure", first + 50000, 150000, 10.0)
            routes.exclude(RouteExclusion("test-window", first + 39000, first + 41000))
            val repeatedHour = Instant.parse("2024-10-27T01:15:00Z").toEpochMilli()
            add("second-session", repeatedHour, 160000, 11.0, session = "b")
            add("out-of-range-end", end, 165000, 12.0, session = "b")

            val fixes = routes.exportFixes(start, end)
            assertEquals(listOf(first, first + 10000, first + 30000, first + 50000, repeatedHour), fixes.map { it.observedAt })
            assertEquals(listOf(true, false, true, true, true), fixes.map { it.startsSegment })
            val output = ByteArrayOutputStream().also { writeRouteGpx(fixes, it) }
            val document = DocumentBuilderFactory.newInstance().apply { isNamespaceAware = true }
                .newDocumentBuilder().parse(output.toByteArray().inputStream())
            val namespace = "http://www.topografix.com/GPX/1/1"
            assertEquals(namespace, document.documentElement.namespaceURI)
            assertEquals("1.1", document.documentElement.getAttribute("version"))
            assertEquals(4, document.getElementsByTagNameNS(namespace, "trkseg").length)
            val points = document.getElementsByTagNameNS(namespace, "trkpt")
            assertEquals(5, points.length)
            assertEquals("0.000000010", points.item(0).attributes.getNamedItem("lat").nodeValue)
            assertEquals("-180.0", points.item(0).attributes.getNamedItem("lon").nodeValue)
            assertEquals("2024-10-27T00:15:00Z", points.item(0).textContent)
            assertEquals("2024-10-27T01:15:00Z", points.item(4).textContent)
        } finally { db.close() }
    }

    @Test
    fun routeWeekClipsLocalDaysAndErasedTimeWithoutDoubleCountingSessions() = runBlocking {
        val app = InstrumentationRegistry.getInstrumentation().targetContext
        val db = Room.inMemoryDatabaseBuilder(app, JournalDatabase::class.java).build()
        try {
            val routes = db.routes()
            val zone = ZoneId.of("Europe/Amsterdam")
            fun at(stamp: String) = Instant.parse(stamp).toEpochMilli()
            fun start(id: String, time: String) = routes.begin(RouteSession(id, 1, at(time), zone.id,
                profile = "MOVING", intervalSeconds = 30))
            fun insert(id: Int, session: String, time: String, accuracy: Float?, gap: Boolean = false, mock: Boolean = false) {
                routes.record(RoutePoint("week-$id", session, at(time), at(time), id.toLong(), 52.0, 5.0, accuracy,
                    "test", true, "MOVING", 30, gap, zone.id, mock))
            }
            start("overnight", "2024-10-26T21:00:00Z")
            insert(1, "overnight", "2024-10-27T00:15:00Z", 40f)
            insert(2, "overnight", "2024-10-27T01:15:00Z", 125f, gap = true)
            insert(3, "overnight", "2024-10-27T02:15:00Z", 5f, mock = true)
            insert(4, "overnight", "2024-10-27T04:15:00Z", 10f)
            routes.end("overnight", at("2024-10-27T23:00:00Z"), "paused")
            start("overlap", "2024-10-27T04:00:00Z")
            routes.end("overlap", at("2024-10-27T08:00:00Z"), "paused")
            routes.exclude(RouteExclusion("first", at("2024-10-27T03:00:00Z"), at("2024-10-27T05:00:00Z")))
            routes.exclude(RouteExclusion("second", at("2024-10-27T04:00:00Z"), at("2024-10-27T06:00:00Z")))
            start("current", "2024-10-28T08:00:00Z")
            insert(5, "current", "2024-10-28T09:00:00Z", null)
            insert(6, "current", "2024-10-28T11:00:00Z", 25f)

            val week = routes.routeWeek(Instant.parse("2024-10-28T10:00:00Z"), zone)
            assertEquals(7, week.size)
            assertEquals(RouteWeekDay(LocalDate.of(2024, 10, 28), 2 * 3_600_000L, RouteDayPoints(1, 0, 0), false), week[0])
            assertEquals(RouteWeekDay(LocalDate.of(2024, 10, 27), 22 * 3_600_000L, RouteDayPoints(2, 1, 1), true), week[1])
            assertEquals(RouteWeekDay(LocalDate.of(2024, 10, 26), 3_600_000L, RouteDayPoints(0, 0, 0), false), week[2])
            assertEquals(RouteWeekDay(LocalDate.of(2024, 10, 22), 0, RouteDayPoints(0, 0, 0), false), week[6])
        } finally { db.close() }
    }

    @Test
    fun localCalendarUsesRetainedRealFixesAndLocalClockBoundaries() = runBlocking {
        val app = InstrumentationRegistry.getInstrumentation().targetContext
        val db = Room.inMemoryDatabaseBuilder(app, JournalDatabase::class.java).build()
        try {
            val routes = db.routes()
            val zone = ZoneId.of("Europe/Amsterdam")
            val session = RouteSession("calendar", 1, 0, zone.id, profile = "MOVING", intervalSeconds = 30)
            routes.begin(session)
            fun insert(id: Int, at: String, mock: Boolean = false) {
                val ms = Instant.parse(at).toEpochMilli()
                routes.record(RoutePoint("calendar-$id", session.id, ms, ms, id.toLong(), 52.0, 5.0, 10f,
                    "test", true, "MOVING", 30, false, zone.id, mock))
            }
            insert(1, "2024-10-25T22:15:00Z")
            insert(2, "2024-10-27T00:15:00Z")
            insert(3, "2024-10-27T01:15:00Z")
            insert(4, "2024-10-27T23:00:00Z")
            insert(5, "2024-10-29T10:00:00Z", mock = true)
            insert(6, "2025-03-29T23:00:00Z")
            insert(7, "2025-03-30T22:00:00Z")
            val october = LocalDate.of(2024, 10, 1)
            suspend fun marked(month: LocalDate, tz: ZoneId) = routes.localCalendarMonth(month, tz).first().filter { it.phone }.map { it.day }
            assertEquals(listOf(26, 27, 28), marked(october, zone))
            assertEquals(listOf(25, 27), marked(october, ZoneId.of("UTC")))
            assertEquals(listOf(30, 31), marked(LocalDate.of(2025, 3, 1), zone))

            val selected = october.withDayOfMonth(27)
            val start = selected.atStartOfDay(zone).toInstant().toEpochMilli()
            val end = selected.plusDays(1).atStartOfDay(zone).toInstant().toEpochMilli()
            assertEquals(25 * 3_600_000L, end - start)
            val before = Instant.parse("2024-10-25T22:15:00Z").toEpochMilli()
            val after = Instant.parse("2024-10-27T23:00:00Z").toEpochMilli()
            assertEquals(RecordedRouteBoundaries(before, after), routes.recordedBoundaries(start, end).first())
            routes.exclude(RouteExclusion("calendar-erasure", start, end))
            val erased = routes.localCalendarMonth(october, zone).first()
            assertEquals(LocalRouteCalendarDay(27, false, true), erased[26])
            assertEquals(LocalRouteCalendarDay(28, true, false), erased[27])

            val earlier = october.withDayOfMonth(26)
            assertEquals(after, routes.recordedBoundaries(earlier.atStartOfDay(zone).toInstant().toEpochMilli(), start).first().next)
            val afterOctober = october.plusMonths(1).atStartOfDay(zone).toInstant().toEpochMilli()
            assertEquals(after, routes.recordedBoundaries(afterOctober, afterOctober + 3_600_000).first().previous)
        } finally { db.close() }
    }

    @Test
    fun mapSeparatesSessionsGapsAndErasedTimeEvenAfterAClockAdjustment() = runBlocking {
        val app = InstrumentationRegistry.getInstrumentation().targetContext
        val db = Room.inMemoryDatabaseBuilder(app, JournalDatabase::class.java).build()
        try {
            val routes = db.routes()
            val session = RouteSession("a", 1, 0, "UTC", profile = "MOVING", intervalSeconds = 30)
            routes.begin(session)
            routes.begin(session.copy(id = "b"))
            fun add(id: Int, time: Long, gap: Boolean = false, sessionId: String = "a") =
                routes.record(RoutePoint("fix-$id", sessionId, time, time, id.toLong(), 0.0, id.toDouble(),
                    null, "test", true, "MOVING", 30, gap, "UTC", true))
            add(1, 990)
            add(2, 800)
            add(3, 700)
            add(4, 600)
            add(5, 550, gap = true)
            add(6, 510, sessionId = "b")
            add(7, 1000, sessionId = "b")
            routes.exclude(RouteExclusion("erased", 650, 750))
            val fixes = routes.mapFixes(500, 1000).first()
            assertEquals(listOf(1.0, 2.0, 4.0, 5.0, 6.0), fixes.map { it.longitude })
            assertEquals(listOf(true, false, true, true, true), fixes.map { it.startsSegment })
        } finally { db.close() }
    }

    @Test
    fun anInvalidMapImportPreservesTheInstalledFile() = runBlocking {
        val directory = java.nio.file.Files.createTempDirectory(
            InstrumentationRegistry.getInstrumentation().targetContext.cacheDir.toPath(), "map-test").toFile()
        try {
            val destination = java.io.File(directory, "region.map")
            val original = byteArrayOf(11, 12, 13)
            destination.writeBytes(original)
            assertTrue(runCatching { byteArrayOf(1, 2, 3).inputStream().use { installRegion(it, destination) } }.isFailure)
            assertArrayEquals(original, destination.readBytes())
            assertEquals(listOf(destination), directory.listFiles()!!.toList())
        } finally { directory.deleteRecursively() }
        Unit
    }

    @Test
    fun incorrectOrCancelledMapDownloadsPreserveTheInstalledFile() = runBlocking {
        val directory = java.nio.file.Files.createTempDirectory(
            InstrumentationRegistry.getInstrumentation().targetContext.cacheDir.toPath(), "map-download-test").toFile()
        try {
            val destination = java.io.File(directory, "region.map")
            val original = byteArrayOf(11, 12, 13)
            destination.writeBytes(original)
            val bytes = ByteArray(256) { it.toByte() }
            val unexpectedHash = OfflineMapOffer("Fixture", bytes.size.toLong(), "0".repeat(64))
            for (input in listOf(bytes, bytes.copyOf(255), bytes.copyOf(257))) {
                val failure = runCatching { input.inputStream().use { installRegion(it, destination, unexpectedHash) } }
                assertTrue(failure.exceptionOrNull() is java.io.IOException)
                assertArrayEquals(original, destination.readBytes())
            }
            val cancelled = runCatching {
                bytes.inputStream().use { installRegion(it, destination, unexpectedHash) { throw CancellationException() } }
            }
            assertTrue(cancelled.exceptionOrNull() is CancellationException)
            assertArrayEquals(original, destination.readBytes())
            assertEquals(listOf(destination), directory.listFiles()!!.toList())
        } finally { directory.deleteRecursively() }
        Unit
    }

    @Test
    fun previousOfflineRouteKeepsItsIdentityAndCanBeExcludedAfterAcknowledgement() = runBlocking {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val app = instrumentation.targetContext
        val name = "route-upgrade-" + java.util.UUID.randomUUID()
        val schema = instrumentation.context.assets.open("ink.roes.lifeline.JournalDatabase/4.json")
            .bufferedReader().use { org.json.JSONObject(it.readText()) }.getJSONObject("database").getJSONArray("entities")
        try {
            app.openOrCreateDatabase(name, android.content.Context.MODE_PRIVATE, null).use { db ->
                for (i in 0 until schema.length()) {
                    val entity = schema.getJSONObject(i)
                    fun create(sql: String) = db.execSQL(sql.replace("${'$'}{TABLE_NAME}", entity.getString("tableName")))
                    create(entity.getString("createSql"))
                    val indices = entity.optJSONArray("indices")
                    for (n in 0 until (indices?.length() ?: 0)) create(indices!!.getJSONObject(n).getString("createSql"))
                }
                db.execSQL("INSERT INTO route_sessions VALUES ('session',1,1000,'UTC',5000,'paused','MOVING',30,1,0,3200)")
                db.execSQL("INSERT INTO route_points VALUES ('point','session',3000,3200,10,0.5,-30,4,'test',1,'MOVING',30,0,'UTC',1)")
                db.version = 4
            }
            val upgraded = Room.databaseBuilder(app, JournalDatabase::class.java, name).build()
            try {
                val routes = upgraded.routes()
                val point = routes.pending("grant").single()
                assertEquals("point", point.id)
                assertEquals(-30.0, point.longitude, 0.0)
                assertEquals(3000L, point.observedAt)
                routes.acknowledge(listOf(point.id), "grant", false)
                assertTrue(routes.pending("grant").isEmpty())
                assertEquals(point.id, routes.pending("new-grant").single().id)
                routes.exclude(RouteExclusion("range", 2000, 4000))
                assertEquals(0, routes.recent().first().single().pointCount)
                val later = RouteSession("active", 1, 2000, "UTC", profile = "MOVING", intervalSeconds = 30)
                routes.begin(later)
                routes.record(point.copy(id = "late-fix", sessionId = later.id))
                assertEquals(0, routes.remaining(listOf("point", "late-fix")))
            } finally { upgraded.close() }
        } finally { app.deleteDatabase(name) }
        Unit
    }

    @Test
    fun batteryBoundariesChargingAndStationaryFixesSelectTheRequestedCadence() {
        val settings = RouteSettings()
        fun cadence(percent: Int?, charging: Boolean = false, saving: Boolean = false, still: Boolean = false) =
            settings.seconds(settings.profile(percent, charging, saving, still))
        assertEquals(30, cadence(31))
        assertEquals(120, cadence(30))
        assertEquals(120, cadence(15))
        assertEquals(900, cadence(14))
        assertEquals(30, cadence(14, charging = true))
        assertEquals(600, cadence(70, still = true))
        assertEquals(900, cadence(70, saving = true, still = true))
        assertEquals(120, cadence(null))
        assertFalse(settings.copy(lowBattery = 31).valid())
        val custom = settings.copy(moving = 10, balancedBattery = 40)
        assertEquals(10, custom.seconds(custom.profile(41, false, false, false)))
        assertEquals(RouteProfile.BALANCED, custom.profile(40, false, false, false))

        fun fix(seconds: Int, latitude: Double, accuracy: Float = 5f) = Location("test").also {
            it.latitude = latitude
            it.accuracy = accuracy
            it.elapsedRealtimeNanos = seconds * 1_000_000_000L
        }
        val motion = RouteMotion()
        motion.observe(fix(1, 0.0), false)
        motion.observe(fix(61, 0.00001), false)
        assertFalse(motion.still)
        motion.observe(fix(121, 0.00001), false)
        assertTrue(motion.still)
        motion.observe(fix(721, 0.01), false)
        assertFalse(motion.still)
        motion.observe(fix(1321, 0.01), true)
        assertFalse(motion.still)
        motion.observe(fix(1500, 0.01, 500f), false)
        assertFalse(motion.still)
    }

    @Test
    fun motionSignalEndsStationarySamplingWithoutUsingAnOlderFix() {
        fun nanos(seconds: Int) = seconds * 1_000_000_000L
        fun fix(seconds: Int) = Location("fixture").also {
            it.latitude = 52.1
            it.longitude = 5.1
            it.accuracy = 5f
            it.elapsedRealtimeNanos = nanos(seconds)
        }
        val motion = RouteMotion()
        val settings = RouteSettings()
        motion.observe(fix(1), false)
        motion.observe(fix(121), false)
        assertTrue(motion.still)
        motion.resumeAt(nanos(120), nanos(121))
        assertTrue(motion.still)

        motion.resumeAt(nanos(151), nanos(121))
        assertFalse(motion.still)
        assertFalse(motion.accepts(nanos(150)))
        assertTrue(motion.accepts(nanos(151)))
        assertEquals(RouteProfile.MOVING, settings.profile(60, false, false, motion.still))
        assertEquals(RouteProfile.BALANCED, settings.profile(20, false, false, motion.still))
        assertEquals(RouteProfile.SAVER, settings.profile(60, true, true, motion.still))
        assertEquals(RouteProfile.SAVER, settings.profile(14, false, false, motion.still))

        motion.observe(fix(155), false)
        motion.observe(fix(274), false)
        assertFalse(motion.still)
        motion.observe(fix(275), false)
        assertTrue(motion.still)
        assertTrue(Json.decodeFromString<RouteSettings>("""{"moving":20}""").wakeOnMotion)
        assertFalse(Json.decodeFromString<RouteSettings>(Json.encodeToString(settings.copy(wakeOnMotion = false))).wakeOnMotion)
    }

    @Test
    fun motionSignalRetriesAndIgnoresDeliveryAfterCancellation() {
        val requests = mutableListOf<(Long?) -> Unit>()
        val received = mutableListOf<Long>()
        var available = false
        var cancelled = 0
        val signal = RouteMotionSignal(request = { deliver ->
            if (available) {
                requests += deliver
                ({ cancelled++ })
            } else null
        }, onMotion = { received += it })
        signal.update(true)
        assertTrue(requests.isEmpty())
        available = true
        signal.update(true)
        signal.update(true)
        assertEquals(1, requests.size)
        requests[0](111)
        requests[0](112)
        assertEquals(listOf(111L), received)

        signal.update(true)
        signal.update(false)
        assertEquals(1, cancelled)
        signal.update(true)
        requests[1](222)
        requests[2](333)
        assertEquals(listOf(111L, 333L), received)
        signal.update(false)
        assertEquals(1, cancelled)
    }

    @Test
    fun interruptedSessionsEndAtTheLastReceiptAndDeletingFinishedRoutesPreservesTheCurrentRun() = runBlocking {
        val app = InstrumentationRegistry.getInstrumentation().targetContext
        val db = Room.inMemoryDatabaseBuilder(app, JournalDatabase::class.java).build()
        try {
            val routes = db.routes()
            val old = RouteSession("old", 1, 1000, "UTC", profile = "MOVING", intervalSeconds = 30)
            routes.begin(old)
            routes.record(RoutePoint("sample", old.id, 2000, 2200, 123, 0.0, 0.0, 8f, "test", true, "MOVING", 30, true, "UTC", true))
            routes.begin(old.copy(id = "fresh", boot = 2))
            routes.recover("fresh", 2, true)
            val recovered = routes.recent().first().single { it.id == "old" }
            assertEquals(2200L, recovered.endedAt)
            assertEquals("reboot", recovered.endReason)
            assertEquals(1, recovered.gapCount)
            routes.eraseFinished()
            assertNull(routes.recent().first().single().endedAt)
            db.openHelper.readableDatabase.query("SELECT count(*) FROM route_points").use {
                assertTrue(it.moveToFirst())
                assertEquals(0, it.getInt(0))
            }
            routes.recover(null, 2, false)
            val revoked = routes.recent().first().single()
            assertEquals("permission", revoked.endReason)
            assertEquals(revoked.startedAt, revoked.endedAt)
        } finally { db.close() }
    }
}
