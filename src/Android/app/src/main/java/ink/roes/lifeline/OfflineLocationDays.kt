package ink.roes.lifeline

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.os.SystemClock
import android.provider.Settings
import android.util.AtomicFile
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.File
import java.time.Instant
import java.time.LocalDate
import kotlinx.coroutines.channels.awaitClose
import kotlinx.coroutines.flow.callbackFlow
import org.json.JSONObject

internal data class OfflineLocationCopy(val day: LocalDate, val savedAt: Instant, val expiresElapsed: Long)

internal class OfflineLocationDays(
    private val context: Context,
    private val phone: PhoneConnection,
    private val elapsed: () -> Long = SystemClock::elapsedRealtime,
    private val bootCount: () -> Int = { Settings.Global.getInt(context.contentResolver, Settings.Global.BOOT_COUNT, -1) },
) {
    private val connectivity = context.getSystemService(ConnectivityManager::class.java)
    val hasNetwork get() = connectivity.activeNetwork != null

    fun networkChanges() = callbackFlow {
        var active = connectivity.activeNetwork
        val callback = object : ConnectivityManager.NetworkCallback() {
            override fun onAvailable(network: Network) {
                if (active != network) trySend(Unit)
                active = network
            }
            override fun onLost(network: Network) {
                if (network == active) {
                    active = null
                    trySend(Unit)
                }
            }
        }
        connectivity.registerDefaultNetworkCallback(callback)
        awaitClose { connectivity.unregisterNetworkCallback(callback) }
    }

    fun days(): List<OfflineLocationCopy> = synchronized(lock) { retained().map { it.second.copy }.sortedByDescending { it.day } }

    fun acceptRevision(revision: String?) = synchronized(lock) {
        retained().filter { it.second.revision != revision }.forEach { it.first.delete() }
    }

    fun remove(day: LocalDate) = synchronized(lock) { file(day).delete() }

    fun save(day: LocalDate, revision: String, credential: String, body: JSONObject): Boolean = synchronized(lock) {
        val pairing = activePairing(credential) ?: return false
        val boot = bootCount()
        if (boot < 0 || !validRevision(revision) || body.optString("day") != day.toString()) return false
        val contents = body.toString().encodeToByteArray()
        if (contents.size > MaxDayBytes) return false
        val created = elapsed()
        val header = JSONObject().put("day", day.toString()).put("pairing", pairing).put("revision", revision)
            .put("boot", boot).put("created", created).put("saved", Instant.now().toEpochMilli()).toString().encodeToByteArray()
        val target = file(day)
        val saved = runCatching {
            val encrypted = PhoneCipher.seal(KeyAlias, contents, header)
            val output = target.startWrite()
            try {
                val data = DataOutputStream(output)
                data.writeInt(header.size)
                data.write(header)
                data.write(encrypted)
                target.finishWrite(output)
            } catch (failure: Exception) {
                target.failWrite(output)
                throw failure
            }
        }.isSuccess
        if (!saved) return false
        retained().sortedByDescending { it.second.copy.expiresElapsed }.drop(MaximumDays).forEach { it.first.delete() }
        true
    }

    fun read(day: LocalDate): ServerLocationDay? = synchronized(lock) {
        val source = file(day)
        if (!source.baseFile.exists()) return null
        val report = runCatching {
            source.openRead().use { stream ->
                val input = DataInputStream(stream)
                val (header, metadata) = readHeader(input, day)
                require(isCurrent(metadata, activePairing(), bootCount(), elapsed()))
                val size = stream.channel.size() - stream.channel.position()
                require(size in 28L..(MaxDayBytes + 28L))
                val encrypted = ByteArray(size.toInt()).also(input::readFully)
                val body = JSONObject(PhoneCipher.open(KeyAlias, encrypted, header).decodeToString())
                ServerLocationDay.read(day, body).copy(offlineCopy = metadata.copy, canEditVisitNames = false,
                    canEditLocationCorrections = false, canEditVisitPosition = false, canReuseVisitNames = false,
                    canSaveVisitNameWithPosition = false,
                    canManageManualVisits = false, canManageManualTrips = false, canEraseGoogleRecords = false)
            }
        }.getOrNull()
        if (report == null) source.delete()
        report
    }

    private fun activePairing(expected: String? = null): String? {
        val origin = phone.origin ?: return null
        val credential = phone.preferences.getString("credential", null) ?: return null
        return PhoneConnection.receiptKey("$origin\n$credential").takeIf { expected == null || credential == expected }
    }

    private fun retained(): List<Pair<AtomicFile, Metadata>> {
        val pairing = activePairing()
        val boot = bootCount()
        val now = elapsed()
        return directory(context).listFiles().orEmpty().filter { it.name.endsWith(Suffix) }.mapNotNull { base ->
            val source = AtomicFile(base)
            val metadata = runCatching {
                val day = LocalDate.parse(base.name.removeSuffix(Suffix))
                source.openRead().use { readHeader(DataInputStream(it), day).second }
            }.getOrNull()
            if (metadata != null && isCurrent(metadata, pairing, boot, now)) source to metadata
            else { source.delete(); null }
        }
    }

    private fun isCurrent(metadata: Metadata, pairing: String?, boot: Int, now: Long) =
        pairing != null && metadata.pairing == pairing && boot >= 0 && metadata.boot == boot &&
            now >= metadata.created && now < metadata.copy.expiresElapsed

    private fun readHeader(input: DataInputStream, day: LocalDate): Pair<ByteArray, Metadata> {
        val size = input.readInt()
        require(size in 1..1024)
        val header = ByteArray(size).also(input::readFully)
        val value = JSONObject(header.decodeToString())
        val revision = value.getString("revision")
        val created = value.getLong("created")
        require(value.getString("day") == day.toString() && validRevision(revision) && created in 0..Long.MAX_VALUE - Lifetime)
        return header to Metadata(value.getString("pairing"), revision, value.getInt("boot"), created,
            OfflineLocationCopy(day, Instant.ofEpochMilli(value.getLong("saved")), created + Lifetime))
    }

    private fun file(day: LocalDate) = AtomicFile(File(directory(context).apply { mkdirs() }, "$day$Suffix"))

    private data class Metadata(val pairing: String, val revision: String, val boot: Int, val created: Long, val copy: OfflineLocationCopy)

    companion object {
        const val MaximumDays = 7
        internal const val Lifetime = 24 * 60 * 60 * 1000L
        private const val MaxDayBytes = 12 * 1024 * 1024
        private const val KeyAlias = "lifeline.location.offline.v1"
        private const val Suffix = ".snapshot"
        private val revisionFormat = Regex("[A-F0-9]{64}")
        private val lock = Any()

        internal fun validRevision(value: String?) = value != null && revisionFormat.matches(value)
        private fun directory(context: Context) = File(context.noBackupFilesDir, "offline-location")

        fun clear(context: Context) = synchronized(lock) { directory(context).listFiles().orEmpty().forEach { it.delete() } }
    }
}
