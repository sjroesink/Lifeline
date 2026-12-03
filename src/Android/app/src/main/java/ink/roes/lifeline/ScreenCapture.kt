package ink.roes.lifeline

import android.app.AppOpsManager
import android.app.usage.UsageEvents
import android.app.usage.UsageEventsQuery
import android.app.usage.UsageStatsManager
import android.content.Context
import android.os.Build
import android.os.PowerManager
import android.os.Process
import android.os.SystemClock
import android.os.UserManager
import android.provider.Settings
import androidx.work.*
import java.util.UUID
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

class ScreenCapture(context: Context, parameters: WorkerParameters) : CoroutineWorker(context, parameters) {
    override suspend fun doWork(): Result = withContext(Dispatchers.IO) {
        val context = applicationContext
        val history = JournalDatabase.open(context).screens()
        val cursor = history.cursor() ?: return@withContext Result.success()
        if (!context.getSystemService(UserManager::class.java).isUserUnlocked) return@withContext Result.retry()
        if (!allowed(context)) { history.stopSession(cursor.session); return@withContext Result.success() }
        val now = System.currentTimeMillis()
        val elapsed = SystemClock.elapsedRealtime()
        val boot = Settings.Global.getInt(context.contentResolver, Settings.Global.BOOT_COUNT)
        if (!screenContinuous(cursor, now, elapsed, boot)) {
            history.advance(cursor, baseline(context), emptyList())
            return@withContext Result.success()
        }
        // Allow recent system events to settle before advancing the exclusive cursor.
        val until = now - 5000
        if (until <= cursor.nextMs) return@withContext Result.success()
        val manager = context.getSystemService(UsageStatsManager::class.java)
        val events = try {
            if (Build.VERSION.SDK_INT >= 35) manager.queryEvents(UsageEventsQuery.Builder(cursor.nextMs, until)
                .setEventTypes(UsageEvents.Event.SCREEN_INTERACTIVE, UsageEvents.Event.SCREEN_NON_INTERACTIVE,
                    UsageEvents.Event.DEVICE_SHUTDOWN, UsageEvents.Event.DEVICE_STARTUP).build())
            else manager.queryEvents(cursor.nextMs, until)
        } catch (_: SecurityException) { history.stopSession(cursor.session); return@withContext Result.success() }
        if (events == null) return@withContext Result.retry()
        val item = UsageEvents.Event()
        val changes = mutableListOf<ScreenChange>()
        while (events.getNextEvent(item)) {
            val state = when (item.eventType) {
                UsageEvents.Event.SCREEN_INTERACTIVE -> true
                UsageEvents.Event.SCREEN_NON_INTERACTIVE -> false
                UsageEvents.Event.DEVICE_SHUTDOWN, UsageEvents.Event.DEVICE_STARTUP -> null
                else -> continue
            }
            changes.add(ScreenChange(item.timeStamp, state))
        }
        if (!allowed(context)) { history.stopSession(cursor.session); return@withContext Result.success() }
        val (next, rows) = screenPeriods(cursor, changes, until, now, elapsed)
        history.advance(cursor, next, rows)
        if (rows.isNotEmpty()) ScreenUpload.schedule(context)
        Result.success()
    }

    companion object {
        fun allowed(context: Context): Boolean = context.getSystemService(AppOpsManager::class.java)
            .unsafeCheckOpNoThrow(AppOpsManager.OPSTR_GET_USAGE_STATS, Process.myUid(), context.packageName) == AppOpsManager.MODE_ALLOWED

        private fun baseline(context: Context): ScreenCursor {
            val now = System.currentTimeMillis()
            return ScreenCursor(session = UUID.randomUUID().toString(), nextMs = now, clockMs = now,
                elapsedMs = SystemClock.elapsedRealtime(), boot = Settings.Global.getInt(context.contentResolver, Settings.Global.BOOT_COUNT),
                anchorMs = now, interactive = context.getSystemService(PowerManager::class.java).isInteractive)
        }

        suspend fun start(context: Context) = withContext(Dispatchers.IO) {
            if (!allowed(context)) return@withContext
            val manager = WorkManager.getInstance(context)
            // Schedule first so a process death cannot strand an enabled cursor without periodic work.
            manager.enqueueUniquePeriodicWork("screen-capture-periodic", ExistingPeriodicWorkPolicy.KEEP,
                PeriodicWorkRequestBuilder<ScreenCapture>(15, TimeUnit.MINUTES).build()).result.get()
            if (allowed(context)) JournalDatabase.open(context).screens().checkpoint(baseline(context))
        }

        suspend fun pause(context: Context) = withContext(Dispatchers.IO) {
            JournalDatabase.open(context).screens().stop()
            val manager = WorkManager.getInstance(context)
            manager.cancelUniqueWork("screen-capture-periodic").result.get()
            manager.cancelUniqueWork("screen-capture-now").result.get()
        }

        fun collect(context: Context) {
            WorkManager.getInstance(context).enqueueUniqueWork("screen-capture-now", ExistingWorkPolicy.KEEP,
                OneTimeWorkRequestBuilder<ScreenCapture>().build())
        }
    }
}
