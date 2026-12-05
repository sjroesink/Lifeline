package ink.roes.lifeline

import android.Manifest
import android.app.ActivityManager
import android.app.ApplicationStartInfo
import android.app.NotificationManager
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.location.LocationManager
import android.os.Build
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow

internal enum class RouteAutomationStatus {
    Idle, Starting, Recording, WaitingForLocation, LocationPermission, BackgroundPermission,
    NotificationsDisabled, LocationDisabled, Interrupted, StorageError,
}

internal object RouteAutomation {
    private val current = MutableStateFlow(RouteAutomationStatus.Idle)
    val status = current.asStateFlow()

    fun preferences(context: Context) = context.getSharedPreferences("route_automation", Context.MODE_PRIVATE)
    fun enabled(context: Context) = preferences(context).getBoolean("enabled", false)

    fun setEnabled(context: Context, enabled: Boolean) {
        preferences(context).edit().putBoolean("enabled", enabled).apply()
        if (!enabled) report(RouteAutomationStatus.Idle)
    }

    fun report(status: RouteAutomationStatus) {
        current.value = status
    }

    fun permissionIssue(context: Context): RouteAutomationStatus? {
        if (!RouteService.permitted(context)) return RouteAutomationStatus.LocationPermission
        if (context.checkSelfPermission(Manifest.permission.ACCESS_BACKGROUND_LOCATION) != PackageManager.PERMISSION_GRANTED) {
            return RouteAutomationStatus.BackgroundPermission
        }
        val notifications = context.getSystemService(NotificationManager::class.java)
        if (!notifications.areNotificationsEnabled() ||
            notifications.getNotificationChannel(RouteService.CHANNEL)?.importance == NotificationManager.IMPORTANCE_NONE
        ) return RouteAutomationStatus.NotificationsDisabled
        return null
    }

    fun start(context: Context) {
        if (!enabled(context)) return
        preferences(context).edit().putInt("last_start_boot", RouteService.bootCount(context)).apply()
        val blocked = permissionIssue(context) ?: RouteAutomationStatus.LocationDisabled.takeUnless {
            context.getSystemService(LocationManager::class.java).isLocationEnabled
        }
        if (blocked != null) {
            report(blocked)
            return
        }
        report(RouteAutomationStatus.Starting)
        try {
            context.startForegroundService(Intent(context, RouteService::class.java).setAction(RouteService.START_AUTOMATIC))
        } catch (_: SecurityException) {
            report(permissionIssue(context) ?: RouteAutomationStatus.Interrupted)
        } catch (_: IllegalStateException) {
            report(RouteAutomationStatus.Interrupted)
        }
    }

    fun resumeAfterBoot(context: Context) {
        if (!enabled(context)) return
        val boot = RouteService.bootCount(context)
        if (boot < 0 || boot == preferences(context).getInt("last_start_boot", -1)) return
        // Android can replay this broadcast after opening a force-stopped app, including after a later reboot.
        if (Build.VERSION.SDK_INT >= 35) {
            val startup = context.getSystemService(ActivityManager::class.java)
                .getHistoricalProcessStartReasons(1).firstOrNull() ?: return
            val launchedByBoot = startup.reason == ApplicationStartInfo.START_REASON_BOOT_COMPLETE ||
                startup.intent?.action == Intent.ACTION_BOOT_COMPLETED
            if (!launchedByBoot || startup.wasForceStopped()) return
        }
        start(context)
    }
}

class RouteBootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action == Intent.ACTION_BOOT_COMPLETED) {
            RouteAutomation.resumeAfterBoot(context)
        }
    }
}
