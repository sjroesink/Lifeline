package ink.roes.lifeline

import android.content.Context
import androidx.room.Dao
import androidx.room.Database
import androidx.room.Entity
import androidx.room.Insert
import androidx.room.PrimaryKey
import androidx.room.Query
import androidx.room.Room
import androidx.room.RoomDatabase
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

    @Query("SELECT count(*) FROM pending_entries")
    fun count(): Flow<Int>

    @Query("SELECT * FROM pending_entries ORDER BY rowid DESC LIMIT 1")
    fun latest(): Flow<PendingEntry?>
}

@Database(entities = [PendingEntry::class], version = 1)
abstract class JournalDatabase : RoomDatabase() {
    abstract fun queue(): JournalQueue

    companion object {
        @Volatile private var instance: JournalDatabase? = null

        fun open(context: Context): JournalDatabase = instance ?: synchronized(this) {
            instance ?: Room.databaseBuilder(context.applicationContext, JournalDatabase::class.java, "journal.db")
                .build().also { instance = it }
        }
    }
}
