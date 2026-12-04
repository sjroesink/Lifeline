package ink.roes.lifeline

import android.app.PendingIntent
import android.appwidget.AppWidgetManager
import android.appwidget.AppWidgetProvider
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.view.View
import android.widget.RemoteViews

class LockScreenWidget : AppWidgetProvider() {
    override fun onUpdate(context: Context, appWidgetManager: AppWidgetManager, appWidgetIds: IntArray) {
        val views = buildViews(context)
        for (id in appWidgetIds) {
            appWidgetManager.updateAppWidget(id, views)
        }
    }

    companion object {
        const val ACTION_RECORD = "ink.roes.lifeline.WIDGET_RECORD_FAVORITE"

        fun refreshAll(context: Context) {
            runCatching {
                val manager = AppWidgetManager.getInstance(context) ?: return
                val ids = manager.getAppWidgetIds(ComponentName(context, LockScreenWidget::class.java))
                if (ids.isEmpty()) return
                val views = buildViews(context)
                for (id in ids) manager.updateAppWidget(id, views)
            }
        }

        fun requestPin(context: Context): Boolean {
            val manager = AppWidgetManager.getInstance(context) ?: return false
            if (!manager.isRequestPinAppWidgetSupported) return false
            return runCatching {
                manager.requestPinAppWidget(ComponentName(context, LockScreenWidget::class.java), null, null)
            }.getOrDefault(false)
        }

        private fun buildViews(context: Context): RemoteViews {
            val views = RemoteViews(context.packageName, R.layout.widget_quick_capture)
            val openApp = PendingIntent.getActivity(
                context,
                0,
                Intent(context, JournalActivity::class.java),
                PendingIntent.FLAG_IMMUTABLE,
            )
            views.setOnClickPendingIntent(R.id.widget_header, openApp)
            views.setOnClickPendingIntent(R.id.widget_empty, openApp)

            val pins = Favorites(context).pinned().take(Favorites.MAX_LOCKSCREEN_PINS)
            val slots = listOf(R.id.widget_btn_1, R.id.widget_btn_2, R.id.widget_btn_3)

            if (pins.isEmpty()) {
                views.setViewVisibility(R.id.widget_empty, View.VISIBLE)
                views.setViewVisibility(R.id.widget_buttons_row, View.GONE)
            } else {
                views.setViewVisibility(R.id.widget_empty, View.GONE)
                views.setViewVisibility(R.id.widget_buttons_row, View.VISIBLE)
                slots.forEachIndexed { index, buttonId ->
                    val favorite = pins.getOrNull(index)
                    if (favorite == null) {
                        views.setViewVisibility(buttonId, View.GONE)
                    } else {
                        views.setViewVisibility(buttonId, View.VISIBLE)
                        views.setTextViewText(buttonId, favorite.name)
                        val intent = Intent(context, CoffeeReceiver::class.java)
                            .setAction(ACTION_RECORD)
                            .setData(Uri.Builder().scheme("lifeline").authority("widget").appendPath(favorite.id).build())
                        val pending = PendingIntent.getBroadcast(context, index + 100, intent, PendingIntent.FLAG_IMMUTABLE)
                        views.setOnClickPendingIntent(buttonId, pending)
                    }
                }
            }
            return views
        }
    }
}
