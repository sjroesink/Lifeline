package ink.roes.lifeline

import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.location.Location
import android.os.BatteryManager
import kotlin.math.max
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json

internal enum class RouteProfile { MOVING, BALANCED, STATIONARY, SAVER }

internal data class RouteBattery(val percent: Int?, val charging: Boolean)

internal fun Context.routeBattery(): RouteBattery {
    val battery = registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED))
    val level = battery?.getIntExtra(BatteryManager.EXTRA_LEVEL, -1) ?: -1
    val scale = battery?.getIntExtra(BatteryManager.EXTRA_SCALE, -1) ?: -1
    val percent = if (scale > 0 && level in 0..scale) (level * 100L / scale).toInt() else null
    return RouteBattery(percent, getSystemService(BatteryManager::class.java).isCharging)
}

@Serializable
internal data class RouteSettings(
    val moving: Int = 30, val balanced: Int = 120, val stationary: Int = 600, val saver: Int = 900,
    val lowBattery: Int = 15, val balancedBattery: Int = 30, val wakeOnMotion: Boolean = true,
) {
    fun valid() = moving in 5..3600 && balanced in moving..3600 && stationary in balanced..7200 &&
        saver in balanced..7200 && lowBattery in 1..98 && balancedBattery in (lowBattery + 1)..99

    fun profile(percent: Int?, charging: Boolean, saving: Boolean, still: Boolean) = when {
        saving || (!charging && percent != null && percent < lowBattery) -> RouteProfile.SAVER
        still -> RouteProfile.STATIONARY
        !charging && (percent == null || percent <= balancedBattery) -> RouteProfile.BALANCED
        else -> RouteProfile.MOVING
    }

    fun seconds(profile: RouteProfile) = when (profile) {
        RouteProfile.MOVING -> moving
        RouteProfile.BALANCED -> balanced
        RouteProfile.STATIONARY -> stationary
        RouteProfile.SAVER -> saver
    }

    fun save(context: Context) {
        require(valid())
        context.getSharedPreferences("route_settings", Context.MODE_PRIVATE).edit()
            .putString("intervals", Json.encodeToString(this)).apply()
    }

    companion object {
        fun load(context: Context): RouteSettings {
            val stored = context.getSharedPreferences("route_settings", Context.MODE_PRIVATE).getString("intervals", null)
            return stored?.let { Json.decodeFromString<RouteSettings>(it) }?.takeIf { it.valid() } ?: RouteSettings()
        }
    }
}

internal class RouteMotion {
    private var anchor: Location? = null
    private var resumedAt = 0L
    var still = false
        private set

    fun resumeAt(timestamp: Long, lastFix: Long) {
        if (!still || timestamp <= lastFix) return
        resumedAt = timestamp
        anchor = null
        still = false
    }

    fun accepts(timestamp: Long): Boolean = timestamp >= resumedAt

    fun observe(fix: Location, gap: Boolean) {
        val start = anchor
        val usable = fix.hasAccuracy() && fix.accuracy in 0f..50f
        if (gap || !usable || start == null ||
            fix.distanceTo(start) > max(20f, fix.accuracy + start.accuracy) ||
            (fix.hasSpeed() && fix.hasSpeedAccuracy() && fix.speed - fix.speedAccuracyMetersPerSecond > 0.6f)) {
            anchor = fix.takeIf { usable }
            still = false
        } else {
            still = fix.elapsedRealtimeNanos - start.elapsedRealtimeNanos >= 120_000_000_000L
        }
    }
}
