package ink.roes.lifeline

import android.content.Context
import androidx.work.*
import java.io.IOException
import java.security.GeneralSecurityException
import java.util.UUID
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONException
import org.json.JSONObject

internal fun ScreenInterval.payload(): JSONObject = JSONObject().put("id", id).put("startMs", startMs)
    .put("endMs", endMs).put("interactive", interactive)

class ScreenUpload(context: Context, parameters: WorkerParameters) : CoroutineWorker(context, parameters) {
    override suspend fun doWork(): Result = withContext(Dispatchers.IO) {
        val phone = PhoneConnection(applicationContext)
        val origin = phone.origin ?: return@withContext Result.success()
        val credential = phone.preferences.getString("credential", null) ?: return@withContext Result.success()
        fun enabled() = !isStopped && phone.preferences.getBoolean(ENABLED, false) &&
            phone.preferences.getString("credential", null) == credential
        if (!enabled()) return@withContext Result.success()
        val grant = PhoneConnection.receiptKey(credential)
        val history = JournalDatabase.open(applicationContext).screens()
        try {
            val token = try { phone.readToken(credential) } catch (_: GeneralSecurityException) {
                phone.forgetIfCurrent(credential)
                return@withContext Result.success()
            }
            val installation = phone.installationKey()
            if (phone.preferences.getBoolean(IDENTITY_ERROR, false)) phone.preferences.edit().remove(IDENTITY_ERROR).apply()
            suspend fun send(rows: List<ScreenInterval>) {
                if (!enabled()) return
                val requestId = UUID.randomUUID().toString()
                val body = JSONObject().put("requestId", requestId).put("installationKey", installation)
                    .put("intervals", JSONArray(rows.map { it.payload() }))
                val reply = MobileApi.screenBatch(origin, token, body)
                if (reply.status == 401) {
                    phone.forgetIfCurrent(credential)
                    return
                }
                if (reply.status == 400 || reply.status == 413) {
                    if (rows.size == 1) history.acknowledge(listOf(rows.single().id), grant, true)
                    else {
                        send(rows.take(rows.size / 2))
                        send(rows.drop(rows.size / 2))
                    }
                    return
                }
                if (reply.status != 200 || reply.body.getString("requestId") != requestId)
                    throw IOException("Unconfirmed screen interval upload.")
                val ids = rows.map { it.id }.toSet()
                fun members(key: String) = reply.body.getJSONArray(key).let { array ->
                    (0 until array.length()).map { array.getString(it) }
                }
                val conflicts = members("conflicts")
                val exceptions = conflicts + members("erased")
                if (!ids.containsAll(exceptions) || exceptions.distinct().size != exceptions.size)
                    throw IOException("Invalid screen interval receipt.")
                history.acknowledge((ids - conflicts.toSet()).toList(), grant, false)
                history.acknowledge(conflicts, grant, true)
            }
            while (enabled()) {
                val batch = history.pending(grant)
                if (batch.isEmpty()) break
                send(batch)
            }
            Result.success()
        } catch (_: IOException) { Result.retry() }
          catch (_: JSONException) { Result.retry() }
          catch (_: GeneralSecurityException) {
              phone.preferences.edit().putBoolean(IDENTITY_ERROR, true).apply()
              Result.failure()
          }
    }

    companion object {
        const val ENABLED = "synchronizeScreenIntervals"
        const val IDENTITY_ERROR = "screenIdentityUnavailable"
        private const val NOW = "screen-upload"
        private const val PERIODIC = "screen-upload-periodic"

        fun schedule(context: Context) {
            val phone = PhoneConnection(context)
            if (!phone.isPaired || !phone.preferences.getBoolean(ENABLED, false)) return
            val network = Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build()
            val manager = WorkManager.getInstance(context)
            manager.enqueueUniqueWork(NOW, ExistingWorkPolicy.APPEND_OR_REPLACE,
                OneTimeWorkRequestBuilder<ScreenUpload>().setConstraints(network).build())
            manager.enqueueUniquePeriodicWork(PERIODIC, ExistingPeriodicWorkPolicy.KEEP,
                PeriodicWorkRequestBuilder<ScreenUpload>(15, TimeUnit.MINUTES).setConstraints(network).build())
        }

        fun setEnabled(context: Context, enabled: Boolean) {
            val phone = PhoneConnection(context)
            if (enabled && !phone.isPaired) return
            check(phone.preferences.edit().putBoolean(ENABLED, enabled).commit())
            if (enabled) schedule(context) else WorkManager.getInstance(context).let {
                it.cancelUniqueWork(NOW)
                it.cancelUniqueWork(PERIODIC)
            }
        }
    }
}
