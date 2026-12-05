package ink.roes.lifeline

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.graphics.drawable.Icon
import android.net.Uri
import android.widget.Toast
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch

internal data class QuickActionDiagnostics(
    val notificationsEnabled: Boolean,
    val channelEnabled: Boolean,
)

internal object QuickActions {
    const val action = "ink.roes.lifeline.RECORD_FAVORITE"
    const val legacyAction = "ink.roes.lifeline.RECORD_COFFEE"
    const val channel = "quick_capture_lockscreen"
    private const val legacyChannel = "quick_capture"
    private const val notificationId = 1

    private fun ensureChannel(context: Context): NotificationManager {
        val manager = context.getSystemService(NotificationManager::class.java)
        manager.deleteNotificationChannel(legacyChannel)
        // Use IMPORTANCE_DEFAULT without sound/vibration so Pixel does not hide it as a silent lock-screen notification.
        val quickChannel = NotificationChannel(
            channel,
            context.getString(R.string.quick_channel),
            NotificationManager.IMPORTANCE_DEFAULT,
        ).apply {
            setSound(null, null)
            enableVibration(false)
            enableLights(false)
            setShowBadge(false)
            lockscreenVisibility = Notification.VISIBILITY_PUBLIC
        }
        manager.createNotificationChannel(quickChannel)
        return manager
    }

    fun diagnostics(context: Context): QuickActionDiagnostics {
        val manager = ensureChannel(context)
        val enabled = manager.areNotificationsEnabled()
        val info = manager.getNotificationChannel(channel)
        val channelOk = info != null &&
            info.importance != NotificationManager.IMPORTANCE_NONE &&
            info.lockscreenVisibility != Notification.VISIBILITY_SECRET
        return QuickActionDiagnostics(enabled, channelOk)
    }

    fun show(context: Context, pins: List<Favorite>): Boolean {
        val manager = ensureChannel(context)
        if (!manager.areNotificationsEnabled() ||
            manager.getNotificationChannel(channel).importance == NotificationManager.IMPORTANCE_NONE) return false

        val open = PendingIntent.getActivity(context, 0,
            Intent(context, JournalActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
        val summary = context.getString(R.string.lockscreen_notification_summary, pins.joinToString(" · ") { it.name })
        val notice = Notification.Builder(context, channel)
            .setSmallIcon(R.drawable.ic_lifeline_mark)
            .setColor(0xFF19392F.toInt())
            .setContentTitle(context.getString(R.string.quick_channel))
            .setContentText(summary)
            .setContentIntent(open)
            .setCategory(Notification.CATEGORY_STATUS)
            .setVisibility(Notification.VISIBILITY_PUBLIC)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
        require(pins.size in 1..Favorites.MAX_LOCKSCREEN_PINS)
        for (favorite in pins) {
            val icon = Icon.createWithResource(context, iconForEntryType(favorite.type.key))
            val intent = Intent(context, CoffeeReceiver::class.java).setAction(action)
                .setData(Uri.Builder().scheme("lifeline").authority("favorite").appendPath(favorite.id).build())
            val capture = PendingIntent.getBroadcast(context, 0, intent, PendingIntent.FLAG_IMMUTABLE)
            notice.addAction(Notification.Action.Builder(icon, favorite.name, capture).setAuthenticationRequired(false).build())
        }
        manager.notify(notificationId, notice.build())
        return true
    }

    fun refresh(context: Context) {
        val store = Favorites(context)
        val manager = context.getSystemService(NotificationManager::class.java)
        if (!store.preferences.contains("favorites") && !store.preferences.contains("enabled")) {
            val legacy = PendingIntent.getBroadcast(context, 0,
                Intent(context, CoffeeReceiver::class.java).setAction(legacyAction),
                PendingIntent.FLAG_NO_CREATE or PendingIntent.FLAG_IMMUTABLE)
            if (legacy != null && manager.activeNotifications.any { it.id == notificationId &&
                it.notification.actions?.any { button -> button.actionIntent == legacy } == true }) store.adoptVisibleCoffee()
        }
        val pins = store.list().filter { it.pinned }
        if (store.enabled && pins.isNotEmpty()) show(context, pins)
        else manager.cancel(notificationId)
    }
}

class CoffeeReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val app = context.applicationContext
        if (intent.action == Intent.ACTION_BOOT_COMPLETED || intent.action == Intent.ACTION_MY_PACKAGE_REPLACED) {
            QuickActions.refresh(app)
            LockScreenTiles.refreshAll(app)
            LockScreenWidget.refreshAll(app)
            return
        }
        val store = Favorites(app)
        val favorite = when (intent.action) {
            QuickActions.action -> {
                if (!store.enabled) return
                val id = intent.data?.lastPathSegment ?: return
                store.list().find { it.id == id && it.pinned } ?: return
            }
            QuickActions.legacyAction -> {
                if (!store.enabled) return
                store.list().find { it.id == "coffee" && it.pinned } ?: return
            }
            LockScreenWidget.ACTION_RECORD -> {
                val id = intent.data?.lastPathSegment ?: return
                store.list().find { it.id == id && it.pinned } ?: return
            }
            else -> return
        }
        val entry = favorite.entry()
        val pending = goAsync()
        CoroutineScope(Dispatchers.Main).launch {
            try {
                JournalDatabase.open(app).queue().insert(entry)
                Toast.makeText(app, app.getString(R.string.quick_recorded, favorite.name), Toast.LENGTH_SHORT).show()
                JournalUpload.schedule(app)
            } catch (_: android.database.SQLException) {
                Toast.makeText(app, R.string.save_failed, Toast.LENGTH_LONG).show()
            } finally {
                pending.finish()
            }
        }
    }
}
