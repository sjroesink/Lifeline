package ink.roes.lifeline

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import java.io.IOException
import java.io.InputStream
import java.io.Reader
import java.net.URI
import java.net.URL
import java.security.KeyStore
import java.security.MessageDigest
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec
import javax.net.ssl.HttpsURLConnection
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import org.json.JSONObject

internal class PhoneConnection(private val context: Context) {
    val preferences = context.getSharedPreferences("phone_connection", Context.MODE_PRIVATE)
    val origin: String? get() = preferences.getString("origin", null)
    val isPaired: Boolean get() = preferences.contains("credential")

    fun pair(address: String, code: String) {
        val uri = URI(address.trim())
        require(uri.scheme.equals("https", true) && uri.host != null && uri.userInfo == null &&
            uri.query == null && uri.fragment == null && uri.path in listOf("", "/"))
        val server = URI("https", null, uri.host.lowercase(), if (uri.port == 443) -1 else uri.port,
            null, null, null).toASCIIString()
        require(origin == null || origin == server)
        val reply = MobileApi.post(server, "pair", JSONObject().put("code", code.trim()))
        if (reply.status != 200) throw IOException("Pairing failed.")
        val token = reply.body.getString("token")
        require(token.matches(Regex("[A-Fa-f0-9]{64}")))
        val encrypted = encrypt(token)
        synchronized(lock) {
            require(origin == null || origin == server)
            check(preferences.edit().putString("origin", server).putString("credential", encrypted).commit())
            OfflineLocationDays.clear(context)
        }
    }

    fun installationKey(): String = synchronized(lock) {
        preferences.getString("routeInstallation", null)?.let { return@synchronized readToken(it) }
        val random = ByteArray(32).also { java.security.SecureRandom().nextBytes(it) }
        val proof = random.joinToString("") { "%02x".format(it) }
        check(preferences.edit().putString("routeInstallation", encrypt(proof)).commit())
        proof
    }

    private fun encrypt(value: String): String = Base64.encodeToString(
        PhoneCipher.seal("lifeline.phone.credential", value.toByteArray()), Base64.NO_WRAP)

    fun readToken(encrypted: String): String = PhoneCipher.open("lifeline.phone.credential",
        Base64.decode(encrypted, Base64.NO_WRAP)).decodeToString()

    fun forgetIfCurrent(encrypted: String) = synchronized(lock) {
        if (preferences.getString("credential", null) == encrypted) {
            preferences.edit().remove("credential").commit()
            OfflineLocationDays.clear(context)
        }
    }

    companion object {
        fun receiptKey(encrypted: String): String = Base64.encodeToString(
            MessageDigest.getInstance("SHA-256").digest(encrypted.toByteArray()), Base64.NO_WRAP)
        private val lock = Any()
    }
}

internal object PhoneCipher {
    private val lock = Any()

    fun seal(alias: String, data: ByteArray, metadata: ByteArray? = null): ByteArray {
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, key(alias))
        if (metadata != null) cipher.updateAAD(metadata)
        return cipher.iv + cipher.doFinal(data)
    }

    fun open(alias: String, data: ByteArray, metadata: ByteArray? = null): ByteArray {
        require(data.size >= 28)
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.DECRYPT_MODE, key(alias), GCMParameterSpec(128, data, 0, 12))
        if (metadata != null) cipher.updateAAD(metadata)
        return cipher.doFinal(data, 12, data.size - 12)
    }

    private fun key(name: String): SecretKey = synchronized(lock) {
        val store = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        store.getKey(name, null) as? SecretKey ?: KeyGenerator.getInstance("AES", "AndroidKeyStore").run {
            init(KeyGenParameterSpec.Builder(name, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).build())
            generateKey()
        }
    }
}

internal object MobileApi {
    private const val maximumLocationDayChars = 12 * 1024 * 1024

    data class Reply(val status: Int, val body: JSONObject, val locationRevision: String? = null)
    class GoogleExportTooLarge : IOException()

    fun post(origin: String, path: String, data: JSONObject, token: String? = null): Reply {
        return request(origin, path, data, token, 2048)
    }

    fun definitions(origin: String, token: String) = request(origin, "entry-types", null, token, 2 * 1024 * 1024)
    fun routeBatch(origin: String, token: String, payload: JSONObject) = request(origin, "routes/batch", payload, token, 16384)
    fun screenBatch(origin: String, token: String, payload: JSONObject) = request(origin, "screen/batch", payload, token, 16384)
    fun locationDay(origin: String, token: String, day: java.time.LocalDate, visit: String?) =
        request(origin, "location-history/day?day=$day" + (visit?.let { "&visit=${android.net.Uri.encode(it)}" } ?: ""),
            null, token, maximumLocationDayChars)
    fun locationPeriod(origin: String, token: String, from: java.time.LocalDate, to: java.time.LocalDate,
        readDay: (java.time.LocalDate, JSONObject) -> Unit): Reply {
        val connection = connect(origin, "location-history/export-period?from=$from&to=$to", token)
        try {
            val status = connection.responseCode
            if (status == 200) {
                if (connection.contentType?.substringBefore(';') != "application/x-ndjson")
                    throw IOException("The location period has an unexpected content type.")
                connection.inputStream.reader(Charsets.UTF_8).use { input ->
                    val records = LocationPeriodRecords(input)
                    var day = from
                    while (day <= to) {
                        val record = records.next(maximumLocationDayChars) ?: throw IOException("Missing location day.")
                        readDay(day, JSONObject(record))
                        day = day.plusDays(1)
                    }
                    if (records.next(64) != "{\"complete\":true}" || records.next(64) != null)
                        throw IOException("The location period is incomplete.")
                }
            }
            return Reply(status, JSONObject())
        } finally {
            connection.disconnect()
        }
    }

    fun locationMonth(origin: String, token: String, month: java.time.LocalDate) =
        request(origin, "location-history/month?month=$month", null, token, 8192)
    fun locationSearch(origin: String, token: String, criteria: JSONObject) =
        request(origin, "location-history/search?fullHistory=true&includeManual=true", criteria, token, 512 * 1024)
    fun locationPlaces(origin: String, token: String) = request(origin, "location-history/places", null, token, 2 * 1024 * 1024)
    fun locationPlaceSummary(origin: String, token: String, place: String, from: java.time.LocalDate, to: java.time.LocalDate) =
        request(origin, "location-history/place-summary?place=${android.net.Uri.encode(place)}&from=$from&to=$to", null, token, 24 * 1024)
    fun locationTravelSummary(origin: String, token: String, from: java.time.LocalDate, to: java.time.LocalDate) =
        request(origin, "location-history/travel-summary?from=$from&to=$to", null, token, 48 * 1024)
    fun locationVisitMap(origin: String, token: String, from: java.time.LocalDate, to: java.time.LocalDate) =
        request(origin, "location-history/visit-map?from=$from&to=$to", null, token, 768 * 1024)
    fun tripSearch(origin: String, token: String, criteria: JSONObject) =
        request(origin, "location-history/trips/search", criteria, token, 32 * 1024)
    fun eraseManualLocation(origin: String, token: String, version: ManualLocationVersion) =
        request(origin, "${version.kind.path}/${version.id}", null, token, 2048, version.revision.toString())
    fun eraseGoogleRecord(origin: String, token: String, id: String, revision: String) =
        request(origin, "location-history/google/records/$id", null, token, 2048, revision)
    fun mapOffer(origin: String, token: String) = request(origin, "offline-map", null, token, 4096)
    fun googleImportAccess(origin: String, token: String) =
        request(origin, "location-history/google/access", null, token, 2048)
    fun exclusions(origin: String, token: String, after: java.util.UUID?) =
        request(origin, "routes/exclusions" + (after?.let { "?after=$it" } ?: ""), null, token, 32768)

    suspend fun downloadMap(origin: String, token: String, offer: OfflineMapOffer, read: suspend (InputStream) -> Unit): Int {
        val connection = connect(origin, "offline-map.map", token)
        try {
            connection.setRequestProperty("If-Match", "\"${offer.sha256}\"")
            connection.setRequestProperty("Accept-Encoding", "identity")
            val status = connection.responseCode
            if (status == 200) {
                if (connection.contentLengthLong != offer.sizeBytes) throw IOException("The map has an unexpected length.")
                connection.inputStream.use { read(it) }
            }
            return status
        } finally {
            connection.disconnect()
        }
    }

    private fun connect(origin: String, path: String, token: String?): HttpsURLConnection =
        (URL("$origin/api/mobile/v1/$path").openConnection() as HttpsURLConnection).apply {
            instanceFollowRedirects = false
            useCaches = false
            connectTimeout = 10000
            readTimeout = 20000
            if (token != null) setRequestProperty("Authorization", "Bearer $token")
        }

    suspend fun googleImport(origin: String, token: String, input: InputStream, zip: Boolean, digest: String?,
        skipConflicts: Boolean): Reply {
        val operation = if (digest == null) "preview" else if (skipConflicts) "import?conflicts=skip" else "import"
        val connection = connect(origin, "location-history/google/$operation", token)
        try {
            connection.requestMethod = "POST"
            connection.doOutput = true
            connection.setChunkedStreamingMode(64 * 1024)
            connection.readTimeout = 120_000
            connection.setRequestProperty("Content-Type", if (zip) "application/zip" else "application/json")
            connection.setRequestProperty("X-Life-Request", "1")
            if (digest != null) connection.setRequestProperty("If-Match", "\"$digest\"")
            connection.outputStream.use { target ->
                val chunk = ByteArray(64 * 1024)
                var bytes = 0L
                while (true) {
                    currentCoroutineContext().ensureActive()
                    val count = input.read(chunk)
                    if (count < 0) break
                    bytes += count
                    if (bytes > 1_073_741_824L) throw GoogleExportTooLarge()
                    target.write(chunk, 0, count)
                }
            }
            return readReply(connection, 192 * 1024)
        } finally {
            connection.disconnect()
        }
    }

    private fun request(origin: String, path: String, data: JSONObject?, token: String?, limit: Int,
        deleteRevision: String? = null): Reply {
        val connection = connect(origin, path, token)
        try {
            if (deleteRevision != null) {
                connection.requestMethod = "DELETE"
                connection.setRequestProperty("If-Match", "\"$deleteRevision\"")
                connection.setRequestProperty("X-Life-Request", "1")
            } else if (data != null) {
                connection.requestMethod = "POST"
                connection.doOutput = true
                connection.setRequestProperty("Content-Type", "application/json")
                connection.setRequestProperty("X-Life-Request", "1")
                connection.outputStream.use { it.write(data.toString().toByteArray()) }
            }
            return readReply(connection, limit)
        } finally {
            connection.disconnect()
        }
    }

    private fun readReply(connection: HttpsURLConnection, limit: Int): Reply {
        val status = connection.responseCode
        val body = if (status == 200) try {
            connection.inputStream.bufferedReader().use {
                val text = StringBuilder()
                val buffer = CharArray(2048)
                while (true) {
                    val read = it.read(buffer)
                    if (read < 0) break
                    if (text.length + read > limit) throw IOException("Oversized mobile API response.")
                    text.append(buffer, 0, read)
                }
                JSONObject(text.toString())
            }
        } catch (problem: IOException) {
            // After a response starts, an incomplete body must not trigger the offline location fallback.
            throw IOException("The mobile API response could not be read.", problem)
        } else JSONObject()
        return Reply(status, body, connection.getHeaderField("X-Life-Location-Revision"))
    }
}

private class LocationPeriodRecords(private val input: Reader) {
    private val buffer = CharArray(8192)
    private var start = 0
    private var end = 0

    fun next(limit: Int): String? {
        val line = StringBuilder()
        while (true) {
            if (start == end) {
                end = input.read(buffer)
                start = 0
                if (end < 0) {
                    if (line.isNotEmpty()) throw IOException("Unterminated location record.")
                    return null
                }
            }
            var newline = start
            while (newline < end && buffer[newline] != '\n') newline++
            val length = newline - start
            if (line.length + length > limit) throw IOException("Oversized location record.")
            line.append(buffer, start, length)
            start = newline
            if (newline < end) {
                start++
                return line.toString()
            }
        }
    }
}
