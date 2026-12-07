package ink.roes.lifeline

import android.os.Bundle
import android.os.SystemClock
import android.view.accessibility.AccessibilityNodeInfo
import androidx.test.core.app.ActivityScenario
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import java.time.Instant
import java.time.ZoneId
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class ManualJournalTest {
    @Test
    fun createsAnUnpairedNoteFromTodayWithoutCreatingAFavorite() {
        val instrument = InstrumentationRegistry.getInstrumentation()
        val app = instrument.targetContext
        val store = Favorites(app)
        val queue = JournalDatabase.open(app).queue()
        assertFalse(PhoneConnection(app).isPaired)
        val before = store.list().size
        val note = "Fixture note " + System.currentTimeMillis()

        fun find(predicate: (AccessibilityNodeInfo) -> Boolean): AccessibilityNodeInfo? {
            val root = instrument.uiAutomation.rootInActiveWindow ?: return null
            val nodes = ArrayDeque<AccessibilityNodeInfo>().apply { add(root) }
            while (nodes.isNotEmpty()) {
                val node = nodes.removeFirst()
                if (node.isVisibleToUser && predicate(node)) return node
                for (index in 0 until node.childCount) node.getChild(index)?.let(nodes::add)
            }
            return null
        }

        fun retry(description: String, action: () -> Boolean) {
            val end = SystemClock.uptimeMillis() + 15_000
            do {
                if (action()) return
                SystemClock.sleep(100)
            } while (SystemClock.uptimeMillis() < end)
            throw AssertionError("Expected fixture journal action: $description")
        }

        fun click(label: Int) = retry(app.getString(label)) {
            val node = find { it.text?.contains(app.getString(label)) == true }
            generateSequence(node) { it.parent }
                .firstOrNull { it.isClickable && it.isEnabled }
                ?.performAction(AccessibilityNodeInfo.ACTION_CLICK) == true
        }

        ActivityScenario.launch(JournalActivity::class.java).use { scenario ->
            click(R.string.journal_new_entry)
            click(R.string.journal_select_type)
            click(R.string.journal_note)
            retry("set note text") {
                find { it.isEditable }?.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, Bundle().apply {
                    putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, note)
                }) == true
            }
            scenario.recreate()
            click(R.string.journal_save)
            val entry = runBlocking {
                withTimeout(10_000) {
                    queue.latest().first { it?.type == "note" && JSONObject(it.valuesJson).optString("text") == note }
                }
            }
            assertNotNull(entry?.schemaJson)
            assertEquals("pending", entry?.syncState)
            assertEquals(before, store.list().size)
        }
    }

    @Test
    fun packsBackdatedDayConfirmationsAndMealPortionProvenance() {
        val local = Instant.parse("2026-03-30T00:05:00Z").atZone(ZoneId.of("America/New_York"))
        val confirmation = FavoriteType("journal.symptom_free", 1, "Fixture confirmation", listOf(
            FavoriteField("day", "Day", "date", required = true),
            FavoriteField("name", "Symptom", "text", required = true),
        ))
        val day = requireNotNull(confirmation.manualValues(mapOf("name" to "Fixture symptom"), local))
        assertEquals("2026-03-29", day.getString("day"))

        val ingredients = """[{"name":"Fixture fruit","grams":"12,5","portionOrigin":"estimated"},{"name":"Fixture salt"}]"""
        val meal = FavoriteType("meal", 2, "Fixture meal", listOf(
            FavoriteField("ingredients", "Ingredients", "ingredients", required = true),
        ))
        assertNull(meal.manualValues(emptyMap(), local))
        val values = requireNotNull(meal.manualValues(mapOf("ingredients" to ingredients), local))
        val rows = values.getJSONArray("ingredients")
        assertEquals(12.5, rows.getJSONObject(0).getDouble("grams"), 0.0)
        assertEquals("estimated", rows.getJSONObject(0).getString("portionOrigin"))
        assertFalse(rows.getJSONObject(1).has("grams"))
        val corrected = requireNotNull(meal.manualValues(mapOf("ingredients" to rows.toString()), local, values))
        assertEquals(rows.toString(), corrected.getJSONArray("ingredients").toString())
        assertNull(meal.manualValues(mapOf("ingredients" to ingredients.replace("12,5", "0")), local))
    }
}
