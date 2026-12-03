package ink.roes.lifeline

import android.app.NotificationManager
import android.os.Build
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class QuickCoffeeTest {
    @Test
    fun notificationActionsPersistSeparateCoffeesWithoutOpeningAnActivity() {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val app = instrumentation.targetContext
        if (Build.VERSION.SDK_INT >= 33) {
            instrumentation.uiAutomation.grantRuntimePermission(app.packageName, android.Manifest.permission.POST_NOTIFICATIONS)
        }
        val queue = JournalDatabase.open(app).queue()
        val store = Favorites(app)
        store.preferences.edit().clear().commit()
        val coffee = store.list().single()
        val inputs = mapOf("cups" to "1", "kind" to app.getString(R.string.coffee_choice))
        store.replace(coffee.id, coffee.name, coffee.type, inputs, true)
        runBlocking {
            val before = queue.count().first()
            try {
                assertTrue(store.enable())
                val action = app.getSystemService(NotificationManager::class.java).activeNotifications
                    .single { it.notification.channelId == "quick_capture" }.notification.actions.single()
                assertFalse(action.isAuthenticationRequired)
                assertTrue(action.actionIntent.isImmutable)
                assertTrue(action.actionIntent.isBroadcast)
                var previousId: String? = null
                for (offset in 1..2) {
                    action.actionIntent.send()
                    withTimeout(10000) { queue.count().first { it == before + offset } }
                    val entry = requireNotNull(queue.latest().first())
                    assertEquals("coffee", entry.type)
                    assertEquals(1, entry.typeVersion)
                    assertEquals(entry.observedAt, entry.recordedAt)
                    assertEquals(1, JSONObject(entry.valuesJson).getInt("cups"))
                    assertNotEquals(previousId, entry.id)
                    previousId = entry.id
                }
                val water = store.types().single { it.key == "water" }
                store.replace(null, "Glass", water, mapOf("ml" to "250"), true)
                store.replace(null, "Bottle", water, mapOf("ml" to "500"), true)
                assertTrue(runCatching { store.replace(null, "Fourth", water, mapOf("ml" to "300"), true) }.isFailure)
                val manager = app.getSystemService(NotificationManager::class.java)
                val buttons = withTimeout(5000) {
                    fun actions() = manager.activeNotifications.single { it.notification.channelId == "quick_capture" }.notification.actions
                    while (actions().size != 3) delay(50)
                    actions()
                }
                assertEquals(3, buttons.size)
                store.remove(store.list().single { it.type.key == "coffee" }.id)
                action.actionIntent.send()
                buttons.single { it.title == "Bottle" }.actionIntent.send()
                withTimeout(10000) { queue.latest().first { it?.type == "water" } }
                assertEquals(500, JSONObject(queue.latest().first()!!.valuesJson).getInt("ml"))
                assertEquals(before + 3, queue.count().first())
                assertEquals(2, Favorites(app).list().count { it.pinned })
                store.disable()
                assertFalse(Favorites(app).enabled)
                withTimeout(5000) { while (manager.activeNotifications.any { it.notification.channelId == "quick_capture" }) delay(50) }
            } finally {
                store.disable()
                store.preferences.edit().clear().commit()
            }
        }
    }
}
