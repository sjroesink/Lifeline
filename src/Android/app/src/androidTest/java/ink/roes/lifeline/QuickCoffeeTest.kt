package ink.roes.lifeline

import android.app.NotificationManager
import android.os.Build
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import kotlinx.serialization.json.Json
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class QuickCoffeeTest {
    @Test
    fun customDefaultsInitializeNewFavoritesAndPreserveExplicitOverrides() {
        val type = Json.decodeFromString<FavoriteType>("""{
            "key":"fixture", "version":2, "label":"Fixture", "fields":[
                {"key":"amount","label":"Amount","kind":"number","defaultValue":0},
                {"key":"shared","label":"Shared","kind":"bool","defaultValue":false},
                {"key":"size","label":"Size","kind":"choice","options":["Klein","Groot"],"defaultValue":"Klein"},
                {"key":"day","label":"Day","kind":"date","defaultValue":"2026-01-01"}
            ]}""")
        val inputs = type.defaultInputs()
        assertEquals(mapOf("amount" to "0", "shared" to "false", "size" to "Klein"), inputs)
        val values = requireNotNull(type.values(inputs + mapOf("amount" to "", "size" to "Groot")))
        val favorite = Favorite("fixture", "Fixture", type, values.toString(), false)
        val entry = Json.decodeFromString<Favorite>(Json.encodeToString(favorite)).entry()
        val saved = JSONObject(entry.valuesJson)
        assertFalse(saved.has("amount"))
        assertEquals(false, saved.get("shared"))
        assertEquals("Groot", saved.getString("size"))
    }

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
                val manager = app.getSystemService(NotificationManager::class.java)
                val channel = requireNotNull(manager.getNotificationChannel(QuickActions.channel))
                assertEquals(NotificationManager.IMPORTANCE_DEFAULT, channel.importance)
                assertNull(channel.sound)
                val action = withTimeout(5000) {
                    while (true) {
                        val found = manager.activeNotifications
                            .firstOrNull { it.notification.channelId == QuickActions.channel }
                            ?.notification?.actions?.singleOrNull()
                        if (found != null) return@withTimeout found
                        delay(50)
                    }
                    error("Unreachable")
                }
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
                val buttons = withTimeout(5000) {
                    fun actions() = manager.activeNotifications.firstOrNull { it.notification.channelId == QuickActions.channel }?.notification?.actions
                    while (actions()?.size != 3) delay(50)
                    requireNotNull(actions())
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
                withTimeout(5000) { while (manager.activeNotifications.any { it.notification.channelId == QuickActions.channel }) delay(50) }
            } finally {
                store.disable()
                store.preferences.edit().clear().commit()
            }
        }
    }

    @Test
    fun lockScreenPinToggleOrderingAndStarterTemplatesStayConsistent() {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val app = instrumentation.targetContext
        if (Build.VERSION.SDK_INT >= 33) {
            instrumentation.uiAutomation.grantRuntimePermission(app.packageName, android.Manifest.permission.POST_NOTIFICATIONS)
        }
        val store = Favorites(app)
        store.preferences.edit().clear().commit()
        try {
            val templates = store.starterTemplates()
            assertTrue(templates.size >= 4)
            val coffee = store.list().single()
            assertTrue(store.togglePin(coffee.id))
            val water = store.types().single { it.key == "water" }
            store.replace(null, "Glass", water, mapOf("ml" to "250"), true)
            store.replace(null, "Bottle", water, mapOf("ml" to "500"), true)
            store.replace(null, "Extra", water, mapOf("ml" to "750"), false)
            val extra = store.list().single { it.name == "Extra" }
            // Cannot pin a fourth favorite while three slots are filled.
            assertFalse(store.togglePin(extra.id))
            // Reordering moves Bottle ahead of Glass in the lock screen notification.
            val bottle = store.list().single { it.name == "Bottle" }
            assertTrue(store.move(bottle.id, -1))
            assertTrue(store.enable())
            val manager = app.getSystemService(NotificationManager::class.java)
            val titles = runBlocking {
                withTimeout(5000) {
                    while (true) {
                        val actions = manager.activeNotifications
                            .firstOrNull { it.notification.channelId == QuickActions.channel }
                            ?.notification?.actions
                        if (actions?.size == 3) return@withTimeout actions.map { it.title.toString() }
                        delay(50)
                    }
                    error("Unreachable")
                }
            }
            assertEquals(listOf(coffee.name, "Bottle", "Glass"), titles)
            // Unpinning one frees a slot for Extra.
            assertTrue(store.togglePin(store.list().single { it.name == "Glass" }.id))
            assertTrue(store.togglePin(store.list().single { it.name == "Extra" }.id))
            assertEquals(3, store.pinned().size)
        } finally {
            store.disable()
            store.preferences.edit().clear().commit()
        }
    }
}
