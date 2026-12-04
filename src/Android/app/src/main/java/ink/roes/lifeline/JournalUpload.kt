package ink.roes.lifeline

import android.content.Context
import androidx.work.*
import java.io.IOException
import java.security.GeneralSecurityException
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONException
import org.json.JSONObject

internal fun PendingEntry.originalPayload(): JSONObject = JSONObject()
    .put("id", id).put("type", type).put("typeVersion", typeVersion).put("zone", zone)
    .put("recordedAt", recordedAt).put("observedAt", observedAt).put("values", JSONObject(valuesJson))

internal fun PendingEntry.correctionPayload(): JSONObject = JSONObject()
    .put("original", originalPayload()).put("expectedVersion", serverVersion)
    .put("observedAt", requireNotNull(editedAt)).put("values", JSONObject(requireNotNull(editedValues)))

internal fun PendingEntry.erasePayload(): JSONObject = JSONObject()
    .put("original", originalPayload()).put("expectedVersion", serverVersion)

class JournalUpload(context: Context, parameters: WorkerParameters) : CoroutineWorker(context, parameters) {
    override suspend fun doWork(): Result = withContext(Dispatchers.IO) {
        val phone = PhoneConnection(applicationContext)
        val server = phone.origin ?: return@withContext Result.success()
        val encrypted = phone.preferences.getString("credential", null) ?: return@withContext Result.success()
        val token = try {
            phone.readToken(encrypted)
        } catch (_: GeneralSecurityException) {
            phone.forgetIfCurrent(encrypted)
            return@withContext Result.success()
        }
        val queue = JournalDatabase.open(applicationContext).queue()
        while (!isStopped) {
            val batch = queue.pending()
            val edits = queue.corrections()
            val erases = queue.deletions()
            if (batch.isEmpty() && edits.isEmpty() && erases.isEmpty()) return@withContext Result.success()
            for (entry in batch + edits) {
                val correcting = entry.syncState == "sent"
                val reply = try {
                    if (correcting) MobileApi.post(server, "entries/correct", entry.correctionPayload(), token)
                    else MobileApi.post(server, "entries", entry.originalPayload(), token)
                }
                    catch (_: IOException) { return@withContext Result.retry() }
                    catch (_: JSONException) { return@withContext Result.retry() }
                suspend fun finishEdit(state: String, version: Int = entry.serverVersion) {
                    queue.finishCorrection(entry.id, entry.serverVersion, requireNotNull(entry.editedAt),
                        requireNotNull(entry.editedValues), state, version)
                }
                when (reply.status) {
                    200 -> {
                        if (reply.body.optString("id") != entry.id) return@withContext Result.retry()
                        if (correcting) {
                            val version = reply.body.optInt("version", -1)
                            if (version != entry.serverVersion + 1) return@withContext Result.retry()
                            finishEdit("sent", version)
                        } else queue.finish(entry.id, "sent")
                    }
                    401 -> { phone.forgetIfCurrent(encrypted); return@withContext Result.success() }
                    410 -> queue.erase(entry.id)
                    400, 413 -> if (correcting) finishEdit("invalid") else queue.finish(entry.id, "rejected")
                    409, 412 -> if (correcting) finishEdit("conflict") else queue.finish(entry.id, "rejected")
                    else -> return@withContext Result.retry()
                }
            }
            for (entry in erases) {
                val reply = try {
                    MobileApi.post(server, "entries/erase", entry.erasePayload(), token)
                }
                    catch (_: IOException) { return@withContext Result.retry() }
                    catch (_: JSONException) { return@withContext Result.retry() }
                when (reply.status) {
                    200 -> {
                        if (reply.body.optString("id") != entry.id) return@withContext Result.retry()
                        queue.erase(entry.id)
                    }
                    410 -> queue.erase(entry.id)
                    401 -> { phone.forgetIfCurrent(encrypted); return@withContext Result.success() }
                    409, 412 -> queue.finishDeleteConflict(entry.id, entry.serverVersion)
                    else -> return@withContext Result.retry()
                }
            }
        }
        Result.retry()
    }

    companion object {
        private val network = Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build()
        fun schedule(context: Context) {
            if (!PhoneConnection(context).isPaired) return
            val manager = WorkManager.getInstance(context)
            manager.enqueueUniqueWork("journal-upload", ExistingWorkPolicy.APPEND_OR_REPLACE,
                OneTimeWorkRequestBuilder<JournalUpload>().setConstraints(network).build())
            manager.enqueueUniquePeriodicWork("journal-reconcile", ExistingPeriodicWorkPolicy.KEEP,
                PeriodicWorkRequestBuilder<JournalUpload>(1, TimeUnit.HOURS).setConstraints(network).build())
        }
    }
}
