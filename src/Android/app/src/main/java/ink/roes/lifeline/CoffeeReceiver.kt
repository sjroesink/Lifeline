package ink.roes.lifeline

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.graphics.drawable.Icon
import android.widget.Toast
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch

object QuickCoffee {
    const val action = "ink.roes.lifeline.RECORD_COFFEE"
    private const val channel = "quick_capture"
    private const val notificationId = 1

    fun show(context: Context): Boolean {
        val manager = context.getSystemService(NotificationManager::class.java)
        manager.createNotificationChannel(NotificationChannel(channel, context.getString(R.string.quick_channel),
            NotificationManager.IMPORTANCE_LOW))
        if (!manager.areNotificationsEnabled() ||
            manager.getNotificationChannel(channel).importance == NotificationManager.IMPORTANCE_NONE) return false

        val capture = PendingIntent.getBroadcast(context, 0,
            Intent(context, CoffeeReceiver::class.java).setAction(action), PendingIntent.FLAG_IMMUTABLE)
        val open = PendingIntent.getActivity(context, 0,
            Intent(context, JournalActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
        val icon = Icon.createWithResource(context, R.drawable.ic_coffee)
        val coffeeAction = Notification.Action.Builder(icon, context.getString(R.string.coffee), capture)
            .setAuthenticationRequired(false).build()
        val notice = Notification.Builder(context, channel)
            .setSmallIcon(R.drawable.ic_coffee)
            .setContentTitle(context.getString(R.string.quick_channel))
            .setContentIntent(open)
            .setVisibility(Notification.VISIBILITY_PUBLIC)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .addAction(coffeeAction).build()
        manager.notify(notificationId, notice)
        return true
    }

    fun hide(context: Context) {
        context.getSystemService(NotificationManager::class.java).cancel(notificationId)
    }
}

class CoffeeReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action != QuickCoffee.action) return
        val app = context.applicationContext
        val entry = PendingEntry.coffee(app)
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
