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
                val payload = JSONObject().put("id", entry.id).put("type", entry.type)
                    .put("typeVersion", entry.typeVersion).put("zone", entry.zone)
                    .put("observedAt", entry.observedAt).put("recordedAt", entry.recordedAt)
                    .put("values", JSONObject(entry.valuesJson))
                assertEquals(200, MobileApi.post(origin, "entries", payload, token).status)
                JournalUpload.schedule(app)
                withTimeout(60000) { queue.count().first { it == 0 } }
                assertEquals("sent", queue.latest().first()?.syncState)
                assertEquals(0, queue.rejectedCount().first())
            }
        } finally {
            HttpsURLConnection.setDefaultSSLSocketFactory(original)
        }
    }
}
