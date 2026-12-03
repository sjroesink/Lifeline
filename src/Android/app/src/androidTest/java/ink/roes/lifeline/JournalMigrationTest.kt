package ink.roes.lifeline

import android.content.Context
import androidx.room.Room
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.runBlocking
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import java.util.UUID

@RunWith(AndroidJUnit4::class)
class JournalMigrationTest {
    @Test
    fun previewCoffeesKeepTheirOriginalIdentityAndBecomeUploadable() {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val app = instrumentation.targetContext
        val file = "upgrade-" + UUID.randomUUID()
        val entry = PendingEntry.create("coffee", 1, JSONObject().put("cups", 1)
            .put("kind", app.getString(R.string.coffee_choice)).toString())
        val schema = instrumentation.context.assets.open("ink.roes.lifeline.JournalDatabase/1.json")
            .bufferedReader().use { JSONObject(it.readText()) }
        val sql = schema.getJSONObject("database").getJSONArray("entities").getJSONObject(0).getString("createSql")
        try {
            app.openOrCreateDatabase(file, Context.MODE_PRIVATE, null).use { db ->
                db.execSQL(sql.replace("${'$'}{TABLE_NAME}", "pending_entries"))
                db.execSQL("INSERT INTO pending_entries VALUES (?,?,?,?,?,?,?)", arrayOf<Any>(
                    entry.id, entry.type, entry.typeVersion, entry.observedAt, entry.recordedAt, entry.zone, entry.valuesJson))
                db.execSQL("INSERT INTO pending_entries VALUES (?,?,?,?,?,?,?)", arrayOf<Any>("old-episode",
                    "headache", 1, "2024-10-26T21:55:00Z", "2024-10-26T21:58:00Z", "Europe/Amsterdam",
                    JSONObject().put("end", "2024-10-27T02:15:00").toString()))
                db.version = 1
            }
            val upgraded = Room.databaseBuilder(app, JournalDatabase::class.java, file)
                .addMigrations(JournalDatabase.addSyncState, JournalDatabase.addCorrections).build()
            try {
                runBlocking {
                    assertEquals(entry, upgraded.queue().byId(entry.id))
                    val episode = requireNotNull(upgraded.queue().byId("old-episode"))
                    assertEquals(java.time.Instant.parse("2024-10-27T01:15:00Z").toEpochMilli(), episode.episodeUntilMs)
                    assertEquals("2024-10-27T02:15:00", JSONObject(episode.valuesJson).getString("end"))
                }
            } finally {
                upgraded.close()
            }
        } finally {
            app.deleteDatabase(file)
        }
    }
}
