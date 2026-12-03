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
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import org.mapsforge.map.reader.MapFile

private val regionWriter = Mutex()
private fun stagingFile(destination: File) = File(destination.parentFile, destination.name + ".incoming")

internal suspend fun installRegion(input: InputStream, destination: File) = regionWriter.withLock {
    val staged = stagingFile(destination)
    try {
        staged.outputStream().use { output ->
            val buffer = ByteArray(128 * 1024)
            while (true) {
                currentCoroutineContext().ensureActive()
                val count = input.read(buffer)
                if (count < 0) break
                output.write(buffer, 0, count)
            }
            output.fd.sync()
        }
        MapFile(staged).close()
        currentCoroutineContext().ensureActive()
        Files.move(staged.toPath(), destination.toPath(), StandardCopyOption.ATOMIC_MOVE,
            StandardCopyOption.REPLACE_EXISTING)
        Unit
    } finally { staged.delete() }
}

class OfflineRegion(app: Application) : AndroidViewModel(app) {
    val file = File(app.filesDir, "region.map")
    var installed by mutableStateOf(file.exists())
        private set
    var generation by mutableIntStateOf(0)
        private set
    var busy by mutableStateOf(false)
        private set
    var failed by mutableStateOf(false)
        private set

    init {
        viewModelScope.launch(Dispatchers.IO) {
            regionWriter.withLock { stagingFile(file).delete() }
        }
    }

    fun importFile(uri: Uri) {
        if (busy) return
        busy = true
        failed = false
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

    fun remove() {
        if (busy) return
        failed = !file.delete() && file.exists()
        installed = file.exists()
        generation++
    }
}
