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

internal object QuickActions {
    const val action = "ink.roes.lifeline.RECORD_FAVORITE"
    const val legacyAction = "ink.roes.lifeline.RECORD_COFFEE"
    private const val channel = "quick_capture"
    private const val notificationId = 1

    fun show(context: Context, pins: List<Favorite>): Boolean {
        val manager = context.getSystemService(NotificationManager::class.java)
        manager.createNotificationChannel(NotificationChannel(channel, context.getString(R.string.quick_channel),
            NotificationManager.IMPORTANCE_LOW))
        if (!manager.areNotificationsEnabled() ||
            manager.getNotificationChannel(channel).importance == NotificationManager.IMPORTANCE_NONE) return false

        val open = PendingIntent.getActivity(context, 0,
            Intent(context, JournalActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
        val icon = Icon.createWithResource(context, R.drawable.ic_coffee)
        val notice = Notification.Builder(context, channel)
            .setSmallIcon(R.drawable.ic_coffee)
            .setContentTitle(context.getString(R.string.quick_channel))
            .setContentIntent(open)
            .setVisibility(Notification.VISIBILITY_PUBLIC)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
        require(pins.size in 1..3)
        for (favorite in pins) {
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
            return
        }
        val id = when (intent.action) {
            QuickActions.action -> intent.data?.lastPathSegment
            QuickActions.legacyAction -> "coffee"
            else -> return
        }
        val store = Favorites(app)
        if (!store.enabled) return
        val entry = store.list().find { it.id == id && it.pinned }?.entry() ?: return
        val pending = goAsync()
        CoroutineScope(Dispatchers.Main).launch {
            try {
                JournalDatabase.open(app).queue().insert(entry)
                Toast.makeText(app, R.string.saved, Toast.LENGTH_SHORT).show()
                JournalUpload.schedule(app)
            } catch (_: android.database.SQLException) {
                Toast.makeText(app, R.string.save_failed, Toast.LENGTH_LONG).show()
            } finally {
                pending.finish()
            }
        }
    }
}
