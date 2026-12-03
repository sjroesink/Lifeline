package ink.roes.lifeline

import android.content.Context
import androidx.work.*
import java.io.IOException
import java.security.GeneralSecurityException
import java.security.MessageDigest
import java.util.UUID
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONException
import org.json.JSONObject

internal fun RoutePoint.payload(): JSONObject = JSONObject()
    .put("id", id).put("sessionId", sessionId).put("observedAt", observedAt).put("receivedAt", receivedAt)
    .put("elapsedNanos", elapsedNanos).put("latitude", latitude).put("longitude", longitude)
    .put("accuracyMeters", accuracyMeters?.toDouble() ?: JSONObject.NULL).put("provider", provider)
    .put("precisePermission", precisePermission).put("profile", profile).put("intervalSeconds", intervalSeconds)
    .put("gapBefore", gapBefore).put("zone", zone).put("mock", mock)

class RouteUpload(context: Context, parameters: WorkerParameters) : CoroutineWorker(context, parameters) {
    override suspend fun doWork(): Result = withContext(Dispatchers.IO) {
        val phone = PhoneConnection(applicationContext)
        val origin = phone.origin ?: return@withContext Result.success()
        val encrypted = phone.preferences.getString("credential", null) ?: return@withContext Result.success()
        val history = JournalDatabase.open(applicationContext).routes()
        val grant = receiptKey(encrypted)
        fun enabled() = !isStopped && phone.preferences.getBoolean(ENABLED, false) &&
            phone.preferences.getString("credential", null) == encrypted
        if (!enabled()) return@withContext Result.success()

        fun checked(reply: MobileApi.Reply): JSONObject {
            if (reply.status == 401) phone.forgetIfCurrent(encrypted)
            if (reply.status != 200) throw IOException("Route server unavailable.")
            return reply.body
        }
        try {
            val token = phone.readToken(encrypted)
            val installation = try { phone.routeInstallationKey() } catch (_: GeneralSecurityException) {
                phone.preferences.edit().putBoolean(IDENTITY_ERROR, true).apply()
                return@withContext Result.failure()
            }
            if (phone.preferences.getBoolean(IDENTITY_ERROR, false))
                phone.preferences.edit().remove(IDENTITY_ERROR).apply()
            suspend fun exclusions() {
                var cursor: UUID? = null
                do {
                    if (!enabled()) return
                    val periods = checked(MobileApi.exclusions(origin, token, cursor)).getJSONArray("periods")
                    for (i in 0 until periods.length()) {
                        val item = periods.getJSONObject(i)
                        val id = UUID.fromString(item.getString("id"))
                        val start = item.getLong("startMs")
                        val end = item.getLong("endMs")
                        if (end <= start || cursor != null && id.toString() <= cursor.toString())
                            throw IOException("Invalid route exclusion page.")
                        history.exclude(RouteExclusion(id.toString(), start, end))
                        cursor = id
                    }
                } while (periods.length() == 100)
            }
            suspend fun send(points: List<RoutePoint>) {
                if (!enabled()) return
                val requestId = UUID.randomUUID().toString()
                val payload = JSONObject().put("requestId", requestId).put("installationKey", installation)
                    .put("points", JSONArray(points.map { it.payload() }))
                val reply = MobileApi.routeBatch(origin, token, payload)
                if (reply.status in listOf(400, 413)) {
                    if (points.size == 1) history.acknowledge(listOf(points.single().id), grant, true)
                    else {
                        val half = points.size / 2
                        send(points.take(half))
                        send(points.drop(half))
                    }
                    return
                }
                val receipt = checked(reply)
                if (receipt.getString("requestId") != requestId) throw IOException("Unexpected route receipt.")
                val ids = points.map { it.id }.toSet()
                fun exceptions(key: String): List<String> {
                    val list = receipt.getJSONArray(key)
                    return (0 until list.length()).map { list.getString(it) }
                }
                val conflicts = exceptions("conflicts")
                val erased = exceptions("erased")
                val excluded = conflicts + erased
                if (!ids.containsAll(excluded) || excluded.toSet().size != excluded.size) throw IOException("Invalid route receipt.")
                history.acknowledge((ids - excluded.toSet()).toList(), grant, false)
                history.acknowledge(conflicts, grant, true)
                if (erased.isNotEmpty()) {
                    exclusions()
                    if (enabled() && history.remaining(erased) > 0) throw IOException("Route erasure awaiting reconciliation.")
                }
            }
            exclusions()
            while (enabled()) {
                val points = history.pending(grant)
                if (points.isEmpty()) break
                send(points)
            }
            Result.success()
        } catch (_: GeneralSecurityException) {
            phone.forgetIfCurrent(encrypted)
            Result.success()
        } catch (_: IOException) { Result.retry() }
          catch (_: JSONException) { Result.retry() }
          catch (_: IllegalArgumentException) { Result.retry() }
    }

    companion object {
        const val ENABLED = "synchronizeRoutes"
        const val IDENTITY_ERROR = "routeIdentityUnavailable"
        private const val NOW = "route-upload"
        private const val PERIODIC = "route-reconcile"
        internal fun receiptKey(encrypted: String): String = android.util.Base64.encodeToString(
            MessageDigest.getInstance("SHA-256").digest(encrypted.toByteArray()), android.util.Base64.NO_WRAP)

        fun schedule(context: Context) {
            val phone = PhoneConnection(context)
            if (!phone.isPaired || !phone.preferences.getBoolean(ENABLED, false)) return
            val manager = WorkManager.getInstance(context)
            val network = Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build()
            manager.enqueueUniqueWork(NOW, ExistingWorkPolicy.APPEND_OR_REPLACE,
                OneTimeWorkRequestBuilder<RouteUpload>().setConstraints(network).build())
            manager.enqueueUniquePeriodicWork(PERIODIC, ExistingPeriodicWorkPolicy.KEEP,
                PeriodicWorkRequestBuilder<RouteUpload>(15, TimeUnit.MINUTES).setConstraints(network).build())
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
