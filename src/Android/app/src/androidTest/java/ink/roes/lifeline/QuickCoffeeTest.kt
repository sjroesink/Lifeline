package ink.roes.lifeline

import android.app.NotificationManager
import android.os.Build
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.flow.first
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
        runBlocking {
            val before = queue.count().first()
            try {
                assertTrue(QuickCoffee.show(app))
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
            } finally {
                QuickCoffee.hide(app)
            }
        }
    }
}
