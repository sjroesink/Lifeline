package ink.roes.lifeline

import android.content.Context
import androidx.room.Dao
import androidx.room.Database
import androidx.room.ColumnInfo
import androidx.room.Entity
import androidx.room.Insert
import androidx.room.PrimaryKey
import androidx.room.Query
import androidx.room.Room
import androidx.room.RoomDatabase
import androidx.room.migration.Migration
import androidx.sqlite.db.SupportSQLiteDatabase
import java.time.Instant
import java.time.ZoneId
import java.util.UUID
import kotlinx.coroutines.flow.Flow
import org.json.JSONObject

@Entity(tableName = "pending_entries")
data class PendingEntry(
    @PrimaryKey val id: String,
    val type: String,
    val typeVersion: Int,
    val observedAt: String,
    val recordedAt: String,
    val zone: String,
    val valuesJson: String,
    @ColumnInfo(defaultValue = "'pending'") val syncState: String = "pending",
) {
    companion object {
        fun coffee(context: Context): PendingEntry {
            val now = Instant.ofEpochMilli(System.currentTimeMillis()).toString()
            val values = JSONObject().put("cups", 1).put("kind", context.getString(R.string.coffee_choice))
            return PendingEntry(UUID.randomUUID().toString(), "coffee", 1, now, now,
                ZoneId.systemDefault().id, values.toString())
        }
    }
}

@Dao
interface JournalQueue {
    @Insert
    suspend fun insert(entry: PendingEntry)

    @Query("SELECT count(*) FROM pending_entries WHERE syncState = 'pending'")
    fun count(): Flow<Int>

    @Query("SELECT count(*) FROM pending_entries WHERE syncState = 'rejected'")
    fun rejectedCount(): Flow<Int>

    @Query("SELECT * FROM pending_entries WHERE syncState = 'pending' ORDER BY rowid LIMIT 20")
    suspend fun pending(): List<PendingEntry>

    @Query("UPDATE pending_entries SET syncState = :state WHERE id = :id AND syncState = 'pending'")
    suspend fun finish(id: String, state: String)

    @Query("DELETE FROM pending_entries WHERE id = :id")
    suspend fun erase(id: String)

    @Query("SELECT * FROM pending_entries ORDER BY rowid DESC LIMIT 1")
    fun latest(): Flow<PendingEntry?>
}

@Database(entities = [PendingEntry::class], version = 2)
abstract class JournalDatabase : RoomDatabase() {
    abstract fun queue(): JournalQueue

    companion object {
        @Volatile private var instance: JournalDatabase? = null
        internal val addSyncState = object : Migration(1, 2) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL("ALTER TABLE pending_entries ADD COLUMN syncState TEXT NOT NULL DEFAULT 'pending'")
            }
        }

        fun open(context: Context): JournalDatabase = instance ?: synchronized(this) {
            instance ?: Room.databaseBuilder(context.applicationContext, JournalDatabase::class.java, "journal.db")
                .addMigrations(addSyncState)
                .build().also { instance = it }
        }
    }
}
