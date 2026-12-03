package ink.roes.lifeline

import android.util.Base64
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import java.io.ByteArrayInputStream
import java.security.KeyStore
import java.security.cert.CertificateFactory
import javax.net.ssl.HttpsURLConnection
import javax.net.ssl.SSLContext
import javax.net.ssl.TrustManagerFactory
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Assume.assumeTrue
import org.junit.Test
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class ServerUploadTest {
    @Test
    fun workManagerDeliversAnOfflineEntryAfterTheFirstReceiptWasLost() {
        val args = InstrumentationRegistry.getArguments()
        val code = args.getString("pairingCode")
        assumeTrue("Requires a disposable Lifeline server and emulator.", code != null)
        val port = requireNotNull(args.getString("serverPort")).toInt()
        require(port in 1024..65535)
        val origin = "https://localhost:$port"
        val cert = CertificateFactory.getInstance("X.509").generateCertificate(ByteArrayInputStream(
            Base64.decode(requireNotNull(args.getString("certificate")), Base64.DEFAULT)))
        val store = KeyStore.getInstance(KeyStore.getDefaultType()).apply {
            load(null)
            setCertificateEntry("test-host", cert)
        }
        val trust = TrustManagerFactory.getInstance(TrustManagerFactory.getDefaultAlgorithm()).apply { init(store) }
        val tls = SSLContext.getInstance("TLS").apply { init(null, trust.trustManagers, null) }
        val original = HttpsURLConnection.getDefaultSSLSocketFactory()
        val app = InstrumentationRegistry.getInstrumentation().targetContext
        val phone = PhoneConnection(app)
        val queue = JournalDatabase.open(app).queue()
        try {
            HttpsURLConnection.setDefaultSSLSocketFactory(tls.socketFactory)
            runBlocking {
                val entry = Favorites(app).list().single { it.type.key == "coffee" }.entry()
                queue.insert(entry)
                val earlier = java.time.Instant.parse(entry.observedAt).minusSeconds(2700).toString()
                val corrected = JSONObject(entry.valuesJson).put("cups", 2).toString()
                assertEquals(1, queue.correct(entry.id, 1, earlier, corrected))
                assertEquals(0, queue.correct(entry.id, 1, earlier, entry.valuesJson))
                assertTrue(queue.corrections().isEmpty())
                phone.pair(origin, requireNotNull(code))
                val favorites = Favorites(app)
                favorites.refreshTypes()
                val headache = favorites.types().single { it.key == "headache" }
                val severity = headache.fields.single { it.key == "severity" }.options!!.first()
                favorites.replace(null, "Test headache", headache, mapOf("severity" to severity), false)
                val configured = Favorites(app).list().single { it.type.key == "headache" }.entry()
                assertEquals(severity, JSONObject(configured.valuesJson).getString("severity"))
                assertFalse(JSONObject(configured.valuesJson).has("end"))
                val encrypted = requireNotNull(phone.preferences.getString("credential", null))
                val token = phone.readToken(encrypted)
                assertFalse(encrypted.contains(token))
                val routes = JournalDatabase.open(app).routes()
                val session = java.util.UUID.randomUUID().toString()
                val time = System.currentTimeMillis()
                routes.begin(RouteSession(session, 1, time, "UTC", profile = "MOVING", intervalSeconds = 30))
                val point = RoutePoint(java.util.UUID.randomUUID().toString(), session, time, time, 1L, 0.0, 0.0, 5f,
                    "fixture", true, "MOVING", 30, false, "UTC", true)
                routes.record(point)
                val erasedAt = args.getString("erasedAt")?.toLong()
                if (erasedAt != null) {
                    val removed = point.copy(id = java.util.UUID.randomUUID().toString(), elapsedNanos = 2L, observedAt = erasedAt)
                    routes.record(removed)
                    routes.acknowledge(listOf(removed.id), PhoneConnection.receiptKey(encrypted), false)
                }
                routes.end(session, time, "paused")
                assertFalse(phone.preferences.getBoolean(RouteUpload.ENABLED, false))
                val initial = JSONObject().put("requestId", java.util.UUID.randomUUID().toString())
                    .put("installationKey", phone.installationKey()).put("points", org.json.JSONArray().put(point.payload()))
                assertEquals(200, MobileApi.routeBatch(origin, token, initial).status)
                RouteUpload.setEnabled(app, true)
                val grant = PhoneConnection.receiptKey(encrypted)
                val screen = JournalDatabase.open(app).screens()
                val start = java.time.Instant.parse("2001-02-01T21:00:00Z").toEpochMilli()
                val sample = ScreenInterval(java.util.UUID.randomUUID().toString(),start,start+1_500_000,true)
                val idle = ScreenInterval(java.util.UUID.randomUUID().toString(),sample.endMs,start+3_600_000,false)
                screen.insert(listOf(sample,idle))
                assertFalse(phone.preferences.getBoolean(ScreenUpload.ENABLED,false))
                val batch = JSONObject().put("requestId",java.util.UUID.randomUUID().toString())
                    .put("installationKey",phone.installationKey()).put("intervals",org.json.JSONArray().put(sample.payload()))
                assertEquals(200, MobileApi.screenBatch(origin,token,batch).status)
                ScreenUpload.setEnabled(app,true)
                withTimeout(60000) { screen.pendingCount(grant).first { it==0 } }
                assertEquals(0, screen.rejectedCount(grant).first())
                withTimeout(60000) { routes.pendingCount(grant).first { it == 0 } }
                assertEquals(0, routes.rejectedCount(grant).first())
                assertEquals(1, routes.recent().first().single { it.id == session }.pointCount)
                assertEquals(200, MobileApi.post(origin, "entries", entry.originalPayload(), token).status)
                val queued = requireNotNull(queue.latest().first())
                assertEquals(2, MobileApi.post(origin, "entries/correct", queued.correctionPayload(), token).body.getInt("version"))
                JournalUpload.schedule(app)
                withTimeout(60000) { queue.count().first { it == 0 } }
                val confirmed = requireNotNull(queue.latest().first())
                assertEquals("sent", confirmed.syncState)
                assertEquals("sent", confirmed.correctionState)
                assertEquals(2, confirmed.serverVersion)
                assertEquals(entry.valuesJson, confirmed.valuesJson)
                assertEquals(earlier, confirmed.editedAt)
                assertEquals(entry.recordedAt, confirmed.recordedAt)
                assertEquals(0, queue.rejectedCount().first())
                val zone = java.time.ZoneId.of("Europe/Amsterdam")
                val onset = java.time.Instant.parse("2024-10-26T21:55:00Z")
                val finish = onset.plusSeconds(1800)
                val episode = newCheckIn(headache, severity, onset, null, zone)
                queue.insert(episode)
                val ended = JSONObject(episode.valuesJson).put("end", finish.toString()).toString()
                assertEquals(1, queue.correct(episode.id, 1, onset.toString(), ended))
                val energy = newCheckIn(favorites.types().single { it.key == "energy" }, "4", onset, finish, zone)
                queue.insert(energy)
                JournalUpload.schedule(app)
                withTimeout(60000) { queue.count().first { it == 0 } }
                assertEquals("sent", queue.byId(energy.id)?.syncState)
                assertEquals("sent", queue.byId(episode.id)?.correctionState)
                assertEquals(2, queue.byId(episode.id)?.serverVersion)
                assertEquals(0, queue.rejectedCount().first())
            }
        } finally {
            ScreenUpload.setEnabled(app, false)
            RouteUpload.setEnabled(app, false)
            HttpsURLConnection.setDefaultSSLSocketFactory(original)
        }
    }
}
