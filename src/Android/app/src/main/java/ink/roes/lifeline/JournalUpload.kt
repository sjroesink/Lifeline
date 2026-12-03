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
            if (batch.isEmpty()) return@withContext Result.success()
            for (entry in batch) {
                val data = JSONObject().put("id", entry.id).put("type", entry.type)
                    .put("typeVersion", entry.typeVersion).put("zone", entry.zone)
                    .put("recordedAt", entry.recordedAt).put("observedAt", entry.observedAt)
                    .put("values", JSONObject(entry.valuesJson))
                val reply = try { MobileApi.post(server, "entries", data, token) }
                    catch (_: IOException) { return@withContext Result.retry() }
                    catch (_: JSONException) { return@withContext Result.retry() }
                when (reply.status) {
                    200 -> if (reply.body.optString("id") == entry.id) queue.finish(entry.id, "sent")
                        else return@withContext Result.retry()
                    401 -> { phone.forgetIfCurrent(encrypted); return@withContext Result.success() }
                    410 -> queue.erase(entry.id)
                    400, 409, 413 -> queue.finish(entry.id, "rejected")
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
