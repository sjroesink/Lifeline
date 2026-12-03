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
                db.version = 1
            }
            val upgraded = Room.databaseBuilder(app, JournalDatabase::class.java, file)
                .addMigrations(JournalDatabase.addSyncState, JournalDatabase.addCorrections).build()
            try {
                assertEquals(entry, runBlocking { upgraded.queue().pending().single() })
            } finally {
                upgraded.close()
            }
        } finally {
            app.deleteDatabase(file)
        }
    }
}
