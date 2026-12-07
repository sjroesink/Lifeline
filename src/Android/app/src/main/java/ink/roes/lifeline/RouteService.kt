package ink.roes.lifeline

import android.Manifest
import android.annotation.SuppressLint
import android.app.*
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.database.SQLException
import android.location.*
import android.os.*
import android.provider.Settings
import android.widget.Toast
import androidx.core.content.ContextCompat
import java.time.ZoneId
import java.util.UUID
import java.util.concurrent.Executor

class RouteService : Service(), LocationListener {
    private val thread = HandlerThread("route-recorder")
    private lateinit var worker: Handler
    private val locations by lazy { getSystemService(LocationManager::class.java) }
    private val history by lazy { JournalDatabase.open(this).routes() }
    private val motionSignal by lazy { RouteMotionSignal.open(this, worker, ::resumeOnMotion) }
    private var session: String? = null
    private var command = 0
    private var settings = RouteSettings()
    private var motion = RouteMotion()
    private var provider: String? = null
    private var profile = RouteProfile.MOVING
    private var lastNanos = 0L
    private var previousInterval = 0
    private var automatic = false
    private var waitingForLocation = false
    private var pendingGap = false
    private val environmentChanges = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) {
            guarded { configure() }
        }
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        thread.start()
        worker = Handler(thread.looper)
        val filter = IntentFilter(LocationManager.MODE_CHANGED_ACTION).apply {
            addAction(PowerManager.ACTION_POWER_SAVE_MODE_CHANGED)
        }
        ContextCompat.registerReceiver(this, environmentChanges, filter, null, worker, ContextCompat.RECEIVER_NOT_EXPORTED)
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val pause = intent?.action == PAUSE
        if (pause) RouteAutomation.setEnabled(this, false)
        val auto = (intent == null || intent.action == START_AUTOMATIC) && RouteAutomation.enabled(this)
        val start = intent?.action == START || auto
        val failure = if (start) promote(auto) else null
        worker.post {
            command = startId
            guarded {
                if (!start) {
                    finish(if (pause) "paused" else "interrupted")
                    return@guarded
                }
                automatic = auto
                waitingForLocation = false
                if (failure != null) {
                    finish(failure)
                    return@guarded
                }
                if (!mayRecord()) return@guarded
                if (session == null) beginRecording()
                if (automatic) RouteUpload.schedule(this)
                configure()
            }
        }
        return if (auto && failure == null) START_STICKY else START_NOT_STICKY
    }

    private fun promote(auto: Boolean): String? {
        return try {
            startForeground(NOTIFICATION_ID, notification(auto), ServiceInfo.FOREGROUND_SERVICE_TYPE_LOCATION)
            null
        } catch (_: SecurityException) {
            "permission"
        } catch (_: IllegalStateException) {
            "interrupted"
        }
    }

    private fun beginRecording() {
        settings = RouteSettings.load(this)
        val id = UUID.randomUUID().toString()
        lastNanos = SystemClock.elapsedRealtimeNanos()
        motion = RouteMotion()
        pendingGap = false
        profile = powerProfile()
        previousInterval = settings.seconds(profile)
        synchronized(sessionLock) {
            recover(this)
            history.begin(RouteSession(id, bootCount(this), System.currentTimeMillis(), ZoneId.systemDefault().id,
                profile = profile.name, intervalSeconds = previousInterval))
            activeSession = id
        }
        session = id
    }

    private fun mayRecord(): Boolean {
        val reason = when {
            automatic && !RouteAutomation.enabled(this) -> "paused"
            automatic && RouteAutomation.permissionIssue(this) != null -> "permission"
            !permitted(this) -> "permission"
            else -> return true
        }
        finish(reason)
        return false
    }

    private val refresh = Runnable { guarded { configure() } }

    private fun powerProfile(): RouteProfile {
        val (percent, charging) = routeBattery()
        return settings.profile(percent, charging, getSystemService(PowerManager::class.java).isPowerSaveMode, motion.still)
    }

    private fun resumeOnMotion(timestamp: Long) = guarded {
        if (session == null || provider == null || profile != RouteProfile.STATIONARY || !mayRecord()) return@guarded
        if (locations.isLocationEnabled && powerProfile() == RouteProfile.STATIONARY) {
            motion.resumeAt(timestamp.coerceAtMost(SystemClock.elapsedRealtimeNanos()), lastNanos)
        }
        configure()
    }

    @SuppressLint("MissingPermission")
    private fun configure() {
        val id = session ?: return
        if (!mayRecord()) return
        val precise = hasPermission(this, Manifest.permission.ACCESS_FINE_LOCATION)
        val candidates = listOfNotNull(LocationManager.FUSED_PROVIDER, LocationManager.GPS_PROVIDER.takeIf { precise },
            LocationManager.NETWORK_PROVIDER)
        val next = if (locations.isLocationEnabled) {
            candidates.firstOrNull { locations.hasProvider(it) && locations.isProviderEnabled(it) }
        } else null
        if (next == null) {
            if (automatic) waitForLocation() else finish("unavailable")
            return
        }
        if (waitingForLocation) lastNanos = SystemClock.elapsedRealtimeNanos()
        val nextProfile = powerProfile()
        if (provider != next || profile != nextProfile) {
            val seconds = settings.seconds(nextProfile)
            val quality = when (nextProfile) {
                RouteProfile.MOVING -> LocationRequest.QUALITY_HIGH_ACCURACY
                RouteProfile.BALANCED -> LocationRequest.QUALITY_BALANCED_POWER_ACCURACY
                else -> LocationRequest.QUALITY_LOW_POWER
            }
            val interval = seconds * 1000L
            val request = LocationRequest.Builder(interval).setMinUpdateIntervalMillis(interval).setQuality(quality).build()
            if (provider != null && provider != next) locations.removeUpdates(this)
            locations.requestLocationUpdates(next, request, Executor { worker.post(it) }, this)
            provider = next
            profile = nextProfile
            history.profile(id, profile.name, seconds)
        }
        motionSignal?.update(settings.wakeOnMotion && profile == RouteProfile.STATIONARY)
        if (automatic) {
            RouteAutomation.report(RouteAutomationStatus.Recording)
            if (waitingForLocation) updateNotification(waiting = false)
            waitingForLocation = false
        }
        scheduleRefresh()
    }

    private fun waitForLocation() {
        motionSignal?.update(false)
        if (provider != null) locations.removeUpdates(this)
        provider = null
        if (!waitingForLocation) {
            pendingGap = true
            waitingForLocation = true
            RouteAutomation.report(RouteAutomationStatus.WaitingForLocation)
            updateNotification(waiting = true)
        }
        scheduleRefresh()
    }

    private fun scheduleRefresh() {
        worker.removeCallbacks(refresh)
        worker.postDelayed(refresh, 60_000)
    }

    override fun onProviderDisabled(provider: String) { guarded { configure() } }
    override fun onProviderEnabled(provider: String) { guarded { configure() } }

    override fun onLocationChanged(location: Location) = guarded {
        val id = session ?: return@guarded
        if (!mayRecord()) return@guarded
        if (!locations.isLocationEnabled) {
            configure()
            return@guarded
        }
        if (waitingForLocation) return@guarded
        if (location.elapsedRealtimeNanos <= lastNanos || !motion.accepts(location.elapsedRealtimeNanos)) return@guarded
        if (location.latitude !in -90.0..90.0 || location.longitude !in -180.0..180.0 || location.time <= 0) return@guarded
        val interval = settings.seconds(profile)
        val gap = pendingGap ||
            (location.elapsedRealtimeNanos - lastNanos) / 1_000_000_000L > maxOf(previousInterval, interval) * 2 + 30
        history.record(RoutePoint(UUID.randomUUID().toString(), id, location.time, System.currentTimeMillis(),
            location.elapsedRealtimeNanos, location.latitude, location.longitude,
            location.accuracy.takeIf { location.hasAccuracy() && it.isFinite() && it >= 0 },
            location.provider ?: provider.orEmpty(), hasPermission(this, Manifest.permission.ACCESS_FINE_LOCATION), profile.name,
            interval, gap, ZoneId.systemDefault().id, location.isMock))
        lastNanos = location.elapsedRealtimeNanos
        previousInterval = interval
        pendingGap = false
        motion.observe(location, gap)
        configure()
    }

    private fun guarded(block: () -> Unit) {
        try { block() }
        catch (_: SecurityException) { finish("permission") }
        catch (_: IllegalArgumentException) { finish("unavailable") }
        catch (_: SQLException) {
            Handler(mainLooper).post { Toast.makeText(this, R.string.save_failed, Toast.LENGTH_LONG).show() }
            finish("storage")
        }
    }

    private fun finish(reason: String) {
        if (automatic && RouteAutomation.enabled(this)) {
            RouteAutomation.report(when (reason) {
                "permission" -> RouteAutomation.permissionIssue(this) ?: RouteAutomationStatus.Interrupted
                "unavailable" -> RouteAutomationStatus.LocationDisabled
                "storage" -> RouteAutomationStatus.StorageError
                else -> RouteAutomationStatus.Interrupted
            })
        }
        stopRecording(reason)
        stopSelfResult(command)
    }

    private fun stopRecording(reason: String) {
        worker.removeCallbacks(refresh)
        motionSignal?.update(false)
        if (provider != null) try { locations.removeUpdates(this) } catch (_: SecurityException) { }
        provider = null
        val id = session ?: return
        synchronized(sessionLock) {
            try { history.end(id, System.currentTimeMillis(), reason) }
            catch (_: SQLException) { /* Recovery closes the session when storage becomes available. */ }
            if (activeSession == id) activeSession = null
        }
        session = null
        RouteUpload.schedule(this)
    }

    override fun onDestroy() {
        unregisterReceiver(environmentChanges)
        worker.post {
            if (automatic && session != null && RouteAutomation.enabled(this)) {
                RouteAutomation.report(RouteAutomationStatus.Interrupted)
            }
            stopRecording("interrupted")
            thread.quitSafely()
        }
        super.onDestroy()
    }

    private fun updateNotification(waiting: Boolean) {
        getSystemService(NotificationManager::class.java).notify(NOTIFICATION_ID, notification(true, waiting))
    }

    private fun notification(auto: Boolean, waiting: Boolean = false): Notification {
        getSystemService(NotificationManager::class.java).createNotificationChannel(
            NotificationChannel(CHANNEL, getString(R.string.route_recording), NotificationManager.IMPORTANCE_LOW))
        val open = PendingIntent.getActivity(this, 0, Intent(this, JournalActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
        val pause = PendingIntent.getService(this, 0, Intent(this, RouteService::class.java).setAction(PAUSE), PendingIntent.FLAG_IMMUTABLE)
        val title = when {
            waiting -> R.string.route_automation_waiting
            auto -> R.string.route_automation_active
            else -> R.string.route_active
        }
        return Notification.Builder(this, CHANNEL).setSmallIcon(R.drawable.ic_route)
            .setContentTitle(getString(title)).setContentIntent(open).setOngoing(true)
            .setForegroundServiceBehavior(Notification.FOREGROUND_SERVICE_IMMEDIATE)
            .setVisibility(Notification.VISIBILITY_PUBLIC).setOnlyAlertOnce(true)
            .addAction(Notification.Action.Builder(null, getString(R.string.route_pause), pause).build()).build()
    }

    companion object {
        const val START = "ink.roes.lifeline.START_ROUTE"
        internal const val START_AUTOMATIC = "ink.roes.lifeline.START_AUTOMATIC_ROUTE"
        const val PAUSE = "ink.roes.lifeline.PAUSE_ROUTE"
        const val CHANNEL = "route_recording"
        private const val NOTIFICATION_ID = 2
        private val sessionLock = Any()
        private var activeSession: String? = null
        internal fun bootCount(context: Context) = Settings.Global.getInt(context.contentResolver, Settings.Global.BOOT_COUNT, -1)
        private fun hasPermission(context: Context, permission: String) =
            context.checkSelfPermission(permission) == PackageManager.PERMISSION_GRANTED
        fun permitted(context: Context) = hasPermission(context, Manifest.permission.ACCESS_COARSE_LOCATION) ||
            hasPermission(context, Manifest.permission.ACCESS_FINE_LOCATION)

        fun recover(context: Context) = synchronized(sessionLock) {
            JournalDatabase.open(context).routes().recover(activeSession, bootCount(context), permitted(context))
        }
    }
}
