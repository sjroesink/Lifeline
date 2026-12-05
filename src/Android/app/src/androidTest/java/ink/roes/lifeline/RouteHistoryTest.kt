package ink.roes.lifeline

import android.location.Location
import androidx.room.Room
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class RouteHistoryTest {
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
