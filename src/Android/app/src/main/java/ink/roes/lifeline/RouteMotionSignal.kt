package ink.roes.lifeline

import android.content.Context
import android.hardware.Sensor
import android.hardware.SensorManager
import android.hardware.TriggerEvent
import android.hardware.TriggerEventListener
import android.os.Handler

internal class RouteMotionSignal(
    private val request: ((Long?) -> Unit) -> (() -> Unit)?,
    private val onMotion: (Long) -> Unit,
) {
    private var cancel: (() -> Unit)? = null
    private var generation = 0L

    // Registration and delivery run on the route worker. A cancelled callback may already be queued.
    fun update(enabled: Boolean) {
        if (!enabled) {
            val stop = cancel ?: return
            cancel = null
            generation++
            stop()
            return
        }
        if (cancel != null) return
        val current = ++generation
        cancel = request { timestamp ->
            if (generation != current || cancel == null) return@request
            // Android automatically cancels this one-shot registration on delivery.
            cancel = null
            if (timestamp != null) onMotion(timestamp)
        }
    }

    companion object {
        private fun SensorManager.motionSensor() =
            getDefaultSensor(Sensor.TYPE_SIGNIFICANT_MOTION)?.takeIf { it.isWakeUpSensor }

        fun supported(context: Context): Boolean = context.getSystemService(SensorManager::class.java)?.motionSensor() != null

        fun open(context: Context, worker: Handler, onMotion: (Long) -> Unit): RouteMotionSignal? {
            val manager = context.getSystemService(SensorManager::class.java) ?: return null
            val sensor = manager.motionSensor() ?: return null
            return RouteMotionSignal(request = { deliver ->
                val listener = object : TriggerEventListener() {
                    override fun onTrigger(event: TriggerEvent?) {
                        val timestamp = event?.timestamp
                        worker.post { deliver(timestamp) }
                    }
                }
                val armed = try { manager.requestTriggerSensor(listener, sensor) }
                    catch (_: SecurityException) { false }
                    catch (_: IllegalArgumentException) { false }
                if (armed) ({
                    manager.cancelTriggerSensor(listener, sensor)
                    Unit
                }) else null
            }, onMotion = onMotion)
        }
    }
}
