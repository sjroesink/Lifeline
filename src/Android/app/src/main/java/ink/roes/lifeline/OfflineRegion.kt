package ink.roes.lifeline

import android.app.Application
import android.net.Uri
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import java.io.File
import java.io.InputStream
import java.io.IOException
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.security.MessageDigest
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import org.mapsforge.map.reader.MapFile
import org.json.JSONObject

internal data class OfflineMapOffer(val name: String, val sizeBytes: Long, val sha256: String) {
    companion object {
        fun read(body: JSONObject): OfflineMapOffer {
            val name = body.getString("name")
            val size = body.getLong("sizeBytes")
            val sha = body.getString("sha256")
            require(name.isNotBlank() && size in 24L..2_147_483_648L && sha.matches(Regex("[0-9a-f]{64}")))
            return OfflineMapOffer(name, size, sha)
        }
    }
}

private val regionWriter = Mutex()
private fun stagingFile(destination: File) = File(destination.parentFile, destination.name + ".incoming")

internal suspend fun installRegion(input: InputStream, destination: File, offer: OfflineMapOffer? = null,
    onProgress: suspend (Int) -> Unit = {}) = regionWriter.withLock {
    val staged = stagingFile(destination)
    try {
        val digest = MessageDigest.getInstance("SHA-256")
        var bytes = 0L
        var progress = 0
        staged.outputStream().use { output ->
            val buffer = ByteArray(128 * 1024)
            while (true) {
                currentCoroutineContext().ensureActive()
                val count = input.read(buffer)
                if (count < 0) break
                if (offer != null) {
                    bytes += count
                    if (bytes > offer.sizeBytes) throw IOException("The map is larger than advertised.")
                    digest.update(buffer, 0, count)
                }
                output.write(buffer, 0, count)
                if (offer != null) {
                    val next = (bytes * 100 / offer.sizeBytes).toInt()
                    if (next != progress) { progress = next; onProgress(progress) }
                }
            }
            output.fd.sync()
        }
        if (offer != null && (bytes != offer.sizeBytes || digest.digest().joinToString("") { "%02x".format(it) } != offer.sha256))
            throw IOException("The map failed verification.")
        MapFile(staged).close()
        currentCoroutineContext().ensureActive()
        Files.move(staged.toPath(), destination.toPath(), StandardCopyOption.ATOMIC_MOVE,
            StandardCopyOption.REPLACE_EXISTING)
        Unit
    } finally { staged.delete() }
}

class OfflineRegion(app: Application) : AndroidViewModel(app) {
    private val phone = PhoneConnection(app)
    val file = File(app.filesDir, "region.map")
    var installed by mutableStateOf(file.exists())
        private set
    var generation by mutableIntStateOf(0)
        private set
    var busy by mutableStateOf(false)
        private set
    var failed by mutableStateOf(false)
        private set
    var downloadFailed by mutableStateOf(false)
        private set
    var downloadPercent by mutableStateOf<Int?>(null)
        private set
    internal var serverOffer by mutableStateOf<ServerLocationState<OfflineMapOffer>?>(null)
        private set
    private var downloadJob: Job? = null

    init {
        viewModelScope.launch(Dispatchers.IO) {
            regionWriter.withLock { stagingFile(file).delete() }
        }
    }

    fun importFile(uri: Uri) {
        if (busy) return
        busy = true
        failed = false
        downloadFailed = false
        viewModelScope.launch {
            try {
                withContext(Dispatchers.IO) {
                    val resolver = getApplication<Application>().contentResolver
                    requireNotNull(resolver.openInputStream(uri)).use { installRegion(it, file) }
                }
                installed = true
                generation++
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                failed = true
            } finally { busy = false }
        }
    }

    internal suspend fun checkServer() {
        serverOffer = ServerLocationState.Loading
        serverOffer = fetchServerLocation(phone, MobileApi::mapOffer, OfflineMapOffer::read)
    }

    internal fun download(offer: OfflineMapOffer) {
        if (busy) return
        busy = true
        failed = false
        downloadFailed = false
        downloadPercent = 0
        downloadJob = viewModelScope.launch {
            var committed = false
            try {
                withContext(Dispatchers.IO) {
                    if (file.parentFile!!.usableSpace < offer.sizeBytes) throw IOException("Insufficient space for a map.")
                    val origin = requireNotNull(phone.origin)
                    val credential = requireNotNull(phone.preferences.getString("credential", null))
                    val status = MobileApi.downloadMap(origin, phone.readToken(credential), offer) { input ->
                        installRegion(input, file, offer) { percent ->
                            withContext(Dispatchers.Main.immediate) { downloadPercent = percent }
                        }
                        committed = true
                    }
                    if (status == 401) phone.forgetIfCurrent(credential)
                    if (status != 200) throw IOException("The server map is unavailable.")
                }
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                downloadFailed = true
            } finally {
                if (committed) generation++
                installed = file.exists()
                busy = false
                downloadPercent = null
                downloadJob = null
            }
        }
    }

    fun cancelDownload() { downloadJob?.cancel() }

    fun remove() {
        if (busy) return
        downloadFailed = false
        failed = !file.delete() && file.exists()
        installed = file.exists()
        generation++
    }
}
