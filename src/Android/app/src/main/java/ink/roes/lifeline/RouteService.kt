package ink.roes.lifeline

import android.Manifest
import android.annotation.SuppressLint
import android.app.*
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
import java.time.ZoneId
import java.util.UUID
import java.util.concurrent.Executor

class RouteService : Service(), LocationListener {
    private val thread = HandlerThread("route-recorder")
    private lateinit var worker: Handler
    private val locations by lazy { getSystemService(LocationManager::class.java) }
    private val history by lazy { JournalDatabase.open(this).routes() }
    private var session: String? = null
    private var command = 0
    private var settings = RouteSettings()
    private var motion = RouteMotion()
    private var provider: String? = null
    private var profile = RouteProfile.MOVING
    private var lastNanos = 0L
    private var previousInterval = 0

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        thread.start()
        worker = Handler(thread.looper)
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val start = intent?.action == START
        val failure = if (start) try {
            startForeground(2, notification(), ServiceInfo.FOREGROUND_SERVICE_TYPE_LOCATION)
            null
        } catch (_: SecurityException) { "permission" }
          catch (_: IllegalStateException) { "interrupted" }
        else null
        worker.post {
            command = startId
            guarded {
                if (start) {
                    if (session == null) {
                        settings = RouteSettings.load(this)
                        val id = UUID.randomUUID().toString()
                        lastNanos = SystemClock.elapsedRealtimeNanos()
                        motion = RouteMotion()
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
                    if (failure != null) finish(failure) else configure()
                } else finish(if (intent?.action == PAUSE) "paused" else "interrupted")
            }
        }
        return START_NOT_STICKY
    }

    private val refresh = Runnable { guarded { configure() } }

    private fun powerProfile(): RouteProfile {
        val battery = registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED))
        val level = battery?.getIntExtra(BatteryManager.EXTRA_LEVEL, -1) ?: -1
        val scale = battery?.getIntExtra(BatteryManager.EXTRA_SCALE, -1) ?: -1
        val percent = if (level >= 0 && scale > 0) level * 100 / scale else null
        val charging = getSystemService(BatteryManager::class.java).isCharging
        return settings.profile(percent, charging, getSystemService(PowerManager::class.java).isPowerSaveMode, motion.still)
    }

    @SuppressLint("MissingPermission")
    private fun configure() {
        val id = session ?: return
        if (!permitted(this)) { finish("permission"); return }
        if (!locations.isLocationEnabled) { finish("unavailable"); return }
        val precise = hasPermission(this, Manifest.permission.ACCESS_FINE_LOCATION)
        val candidates = listOfNotNull(LocationManager.FUSED_PROVIDER, LocationManager.GPS_PROVIDER.takeIf { precise },
            LocationManager.NETWORK_PROVIDER)
        val next = candidates.firstOrNull { locations.hasProvider(it) && locations.isProviderEnabled(it) }
        if (next == null) { finish("unavailable"); return }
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
        worker.removeCallbacks(refresh)
        worker.postDelayed(refresh, 60_000)
    }

    override fun onProviderDisabled(provider: String) { guarded { configure() } }

    override fun onLocationChanged(location: Location) = guarded {
        val id = session ?: return@guarded
        if (location.elapsedRealtimeNanos <= lastNanos) return@guarded
        if (location.latitude !in -90.0..90.0 || location.longitude !in -180.0..180.0 || location.time <= 0) return@guarded
        if (!permitted(this)) { finish("permission"); return@guarded }
        val interval = settings.seconds(profile)
        val gap = (location.elapsedRealtimeNanos - lastNanos) / 1_000_000_000L > maxOf(previousInterval, interval) * 2 + 30
        history.record(RoutePoint(UUID.randomUUID().toString(), id, location.time, System.currentTimeMillis(),
            location.elapsedRealtimeNanos, location.latitude, location.longitude,
            location.accuracy.takeIf { location.hasAccuracy() && it.isFinite() && it >= 0 },
            location.provider ?: provider.orEmpty(), hasPermission(this, Manifest.permission.ACCESS_FINE_LOCATION), profile.name,
            interval, gap, ZoneId.systemDefault().id, location.isMock))
        lastNanos = location.elapsedRealtimeNanos
        previousInterval = interval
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
        stopRecording(reason)
        stopSelfResult(command)
    }

    private fun stopRecording(reason: String) {
        worker.removeCallbacks(refresh)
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
        worker.post {
            stopRecording("interrupted")
            thread.quitSafely()
        }
        super.onDestroy()
    }

    private fun notification(): Notification {
        getSystemService(NotificationManager::class.java).createNotificationChannel(
            NotificationChannel(CHANNEL, getString(R.string.route_recording), NotificationManager.IMPORTANCE_LOW))
        val open = PendingIntent.getActivity(this, 0, Intent(this, JournalActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
        val pause = PendingIntent.getService(this, 0, Intent(this, RouteService::class.java).setAction(PAUSE), PendingIntent.FLAG_IMMUTABLE)
        return Notification.Builder(this, CHANNEL).setSmallIcon(R.drawable.ic_route)
            .setContentTitle(getString(R.string.route_active)).setContentIntent(open).setOngoing(true)
            .setForegroundServiceBehavior(Notification.FOREGROUND_SERVICE_IMMEDIATE)
            .setVisibility(Notification.VISIBILITY_PUBLIC).setOnlyAlertOnce(true)
            .addAction(Notification.Action.Builder(null, getString(R.string.route_pause), pause).build()).build()
    }

    companion object {
        const val START = "ink.roes.lifeline.START_ROUTE"
        const val PAUSE = "ink.roes.lifeline.PAUSE_ROUTE"
        const val CHANNEL = "route_recording"
        private val sessionLock = Any()
        private var activeSession: String? = null
        private fun bootCount(context: Context) = Settings.Global.getInt(context.contentResolver, Settings.Global.BOOT_COUNT, -1)
        private fun hasPermission(context: Context, permission: String) =
            context.checkSelfPermission(permission) == PackageManager.PERMISSION_GRANTED
        fun permitted(context: Context) = hasPermission(context, Manifest.permission.ACCESS_COARSE_LOCATION) ||
            hasPermission(context, Manifest.permission.ACCESS_FINE_LOCATION)

        fun recover(context: Context) = synchronized(sessionLock) {
            JournalDatabase.open(context).routes().recover(activeSession, bootCount(context), permitted(context))
        }
    }
}
