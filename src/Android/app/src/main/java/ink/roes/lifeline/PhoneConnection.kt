package ink.roes.lifeline

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import java.io.IOException
import java.net.URI
import java.net.URL
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec
import javax.net.ssl.HttpsURLConnection
import org.json.JSONObject

internal class PhoneConnection(context: Context) {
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
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, key())
        val encrypted = Base64.encodeToString(cipher.iv + cipher.doFinal(token.toByteArray()), Base64.NO_WRAP)
        synchronized(lock) {
            require(origin == null || origin == server)
            check(preferences.edit().putString("origin", server).putString("credential", encrypted).commit())
        }
    }

    fun readToken(encrypted: String): String {
        val bytes = Base64.decode(encrypted, Base64.NO_WRAP)
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.DECRYPT_MODE, key(), GCMParameterSpec(128, bytes.copyOfRange(0, 12)))
        return cipher.doFinal(bytes.copyOfRange(12, bytes.size)).decodeToString()
    }

    fun forgetIfCurrent(encrypted: String) = synchronized(lock) {
        if (preferences.getString("credential", null) == encrypted)
            preferences.edit().remove("credential").commit()
    }

    companion object {
        private val lock = Any()
        private fun key(): SecretKey = synchronized(lock) {
            val name = "lifeline.phone.credential"
            val store = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
            store.getKey(name, null) as? SecretKey ?: KeyGenerator.getInstance("AES", "AndroidKeyStore").run {
                init(KeyGenParameterSpec.Builder(name, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                    .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                    .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).build())
                generateKey()
            }
        }
    }
}

internal object MobileApi {
    data class Reply(val status: Int, val body: JSONObject)

    fun post(origin: String, path: String, data: JSONObject, token: String? = null): Reply {
        val connection = URL("$origin/api/mobile/v1/$path").openConnection() as HttpsURLConnection
        try {
            connection.instanceFollowRedirects = false
            connection.useCaches = false
            connection.connectTimeout = 10000
            connection.readTimeout = 20000
            connection.requestMethod = "POST"
            connection.doOutput = true
            connection.setRequestProperty("Content-Type", "application/json")
            connection.setRequestProperty("X-Life-Request", "1")
            if (token != null) connection.setRequestProperty("Authorization", "Bearer $token")
            connection.outputStream.use { it.write(data.toString().toByteArray()) }
            val status = connection.responseCode
            val body = if (status == 200) connection.inputStream.bufferedReader().use {
                val buffer = CharArray(2049)
                var used = 0
                while (used < buffer.size) {
                    val read = it.read(buffer, used, buffer.size - used)
                    if (read < 0) break
                    used += read
                }
                if (used == buffer.size) throw IOException("Oversized mobile API response.")
                JSONObject(String(buffer, 0, used))
            } else JSONObject()
            return Reply(status, body)
        } finally {
            connection.disconnect()
        }
    }
}
