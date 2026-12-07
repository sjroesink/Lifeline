package ink.roes.lifeline

import android.content.Context
import androidx.room.Dao
import androidx.room.Database
import androidx.room.AutoMigration
import androidx.room.ColumnInfo
import androidx.room.Entity
import androidx.room.Insert
import androidx.room.OnConflictStrategy
import androidx.room.PrimaryKey
import androidx.room.Query
import androidx.room.Index
import androidx.room.Transaction
import androidx.room.migration.AutoMigrationSpec
import androidx.room.Room
import androidx.room.RoomDatabase
import androidx.room.migration.Migration
import androidx.sqlite.db.SupportSQLiteDatabase
import java.time.Instant
import java.time.ZoneId
import java.util.UUID
import kotlinx.coroutines.flow.Flow

@Entity(tableName = "pending_entries", indices = [Index("type")])
data class PendingEntry(
    @PrimaryKey val id: String,
    val type: String,
    val typeVersion: Int,
    val observedAt: String,
    val recordedAt: String,
    val zone: String,
    val valuesJson: String,
    @ColumnInfo(defaultValue = "'pending'") val syncState: String = "pending",
    val schemaJson: String? = null,
    @ColumnInfo(defaultValue = "1") val serverVersion: Int = 1,
    val editedAt: String? = null,
    val editedValues: String? = null,
    @ColumnInfo(defaultValue = "'none'") val correctionState: String = "none",
    val episodeUntilMs: Long? = null,
) {
    companion object {
        fun create(type: String, version: Int, values: String): PendingEntry {
            val now = Instant.ofEpochMilli(System.currentTimeMillis()).toString()
            return PendingEntry(UUID.randomUUID().toString(), type, version, now, now, ZoneId.systemDefault().id, values)
        }
    }
}

@Dao
interface JournalQueue {
    @Insert
    suspend fun insert(entry: PendingEntry)

    @Insert(onConflict = OnConflictStrategy.IGNORE)
    suspend fun insertOnce(entry: PendingEntry)

    @Query("SELECT count(*) FROM pending_entries WHERE syncState = 'pending' OR (syncState = 'sent' AND correctionState IN ('pending', 'delete_pending'))")
    fun count(): Flow<Int>

    @Query("SELECT count(*) FROM pending_entries WHERE syncState = 'rejected'")
    fun rejectedCount(): Flow<Int>

    @Query("SELECT * FROM pending_entries WHERE syncState = 'pending' ORDER BY rowid LIMIT 20")
    suspend fun pending(): List<PendingEntry>

    @Query("UPDATE pending_entries SET syncState = :state WHERE id = :id AND syncState = 'pending'")
    suspend fun finish(id: String, state: String)

    @Query("SELECT * FROM pending_entries WHERE id=:id") suspend fun byId(id: String): PendingEntry?

    @Query("""SELECT * FROM pending_entries WHERE type IN ('energy','mood','headache')
        AND correctionState != 'delete_pending'
        AND julianday(coalesce(editedAt,observedAt))<julianday(:untilMs/1000.0,'unixepoch')
        AND (julianday(coalesce(editedAt,observedAt))>=julianday(:fromMs/1000.0,'unixepoch')
            OR (episodeUntilMs>:fromMs AND (episodeUntilMs<>$OPEN_EPISODE OR :fromMs<=strftime('%s','now')*1000)))
        ORDER BY julianday(coalesce(editedAt,observedAt)),rowid""")
    fun checkIns(fromMs: Long, untilMs: Long): Flow<List<PendingEntry>>

    @Query("""UPDATE pending_entries SET editedAt=:observedAt, editedValues=:valuesJson, correctionState='pending',
        episodeUntilMs=:until
        WHERE id=:id AND serverVersion=:version AND syncState!='rejected' AND correctionState IN ('none','sent','invalid')""")
    suspend fun updateCorrection(id: String, version: Int, observedAt: String, valuesJson: String, until: Long?): Int

    @Transaction suspend fun correct(id: String, version: Int, observedAt: String, valuesJson: String): Int {
        val current = byId(id) ?: return 0
        val until = if (current.type in listOf("headache", "energy", "mood")) episodeUntil(org.json.JSONObject(valuesJson), current.zone,
            current.type == "headache" && current.episodeUntilMs != null) else null
        if (until != null && until <= Instant.parse(observedAt).toEpochMilli()) return 0
        return updateCorrection(id, version, observedAt, valuesJson, until)
    }

    @Query("SELECT * FROM pending_entries WHERE syncState='sent' AND correctionState='pending' ORDER BY rowid LIMIT 20")
    suspend fun corrections(): List<PendingEntry>

    @Query("""UPDATE pending_entries SET correctionState=:state, serverVersion=:nextVersion
        WHERE id=:id AND serverVersion=:version AND correctionState='pending' AND editedAt=:at AND editedValues=:valuesJson""")
    suspend fun finishCorrection(id: String, version: Int, at: String, valuesJson: String, state: String, nextVersion: Int)

    @Query("SELECT * FROM pending_entries WHERE syncState='sent' AND correctionState='delete_pending' ORDER BY rowid LIMIT 20")
    suspend fun deletions(): List<PendingEntry>

    @Query("""UPDATE pending_entries SET correctionState='delete_pending'
        WHERE id=:id AND serverVersion=:version AND syncState='sent'
        AND correctionState IN ('none','sent','invalid','conflict','delete_conflict')""")
    suspend fun markDeletePending(id: String, version: Int): Int

    @Query("""UPDATE pending_entries SET correctionState='delete_conflict'
        WHERE id=:id AND serverVersion=:version AND syncState='sent' AND correctionState='delete_pending'""")
    suspend fun finishDeleteConflict(id: String, version: Int)

    @Transaction suspend fun requestDelete(id: String, version: Int): Int {
        val current = byId(id) ?: return 0
        if (current.syncState != "sent") {
            erase(id)
            return 1
        }
        return markDeletePending(id, version)
    }

    @Query("DELETE FROM pending_entries WHERE id = :id")
    suspend fun erase(id: String)

    @Query("SELECT * FROM pending_entries ORDER BY rowid DESC LIMIT 1")
    fun latest(): Flow<PendingEntry?>

    @Query("SELECT * FROM pending_entries ORDER BY rowid DESC LIMIT 10")
    fun recent(): Flow<List<PendingEntry>>
}

@Database(entities = [PendingEntry::class, RouteSession::class, RoutePoint::class, RouteExclusion::class, NamedPlace::class,
    TravelCorrection::class, ScreenCursor::class, ScreenInterval::class], version = 10,
    autoMigrations = [AutoMigration(from = 9, to = 10), AutoMigration(from = 8, to = 9), AutoMigration(from = 3, to = 4), AutoMigration(from = 4, to = 5),
        AutoMigration(from = 5, to = 6), AutoMigration(from = 6, to = 7), AutoMigration(from = 7, to = 8,
            spec = JournalDatabase.CheckInMigration::class)])
abstract class JournalDatabase : RoomDatabase() {
    abstract fun queue(): JournalQueue
    abstract fun routes(): RouteHistory
    abstract fun screens(): ScreenHistory

    class CheckInMigration : AutoMigrationSpec {
        override fun onPostMigrate(db: SupportSQLiteDatabase) {
            db.query("SELECT id,zone,coalesce(editedValues,valuesJson) FROM pending_entries WHERE type='headache'").use { rows ->
                while (rows.moveToNext()) {
                    val until = runCatching { episodeUntil(org.json.JSONObject(rows.getString(2)), rows.getString(1), false) }.getOrNull()
                    if (until != null) db.execSQL("UPDATE pending_entries SET episodeUntilMs=? WHERE id=?", arrayOf(until, rows.getString(0)))
                }
            }
        }
    }

    companion object {
        @Volatile private var instance: JournalDatabase? = null
        internal val addSyncState = object : Migration(1, 2) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL("ALTER TABLE pending_entries ADD COLUMN syncState TEXT NOT NULL DEFAULT 'pending'")
            }
        }
        internal val addCorrections = object : Migration(2, 3) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL("ALTER TABLE pending_entries ADD COLUMN schemaJson TEXT")
                db.execSQL("ALTER TABLE pending_entries ADD COLUMN serverVersion INTEGER NOT NULL DEFAULT 1")
                db.execSQL("ALTER TABLE pending_entries ADD COLUMN editedAt TEXT")
                db.execSQL("ALTER TABLE pending_entries ADD COLUMN editedValues TEXT")
                db.execSQL("ALTER TABLE pending_entries ADD COLUMN correctionState TEXT NOT NULL DEFAULT 'none'")
            }
        }

        fun open(context: Context): JournalDatabase = instance ?: synchronized(this) {
            instance ?: Room.databaseBuilder(context.applicationContext, JournalDatabase::class.java, "journal.db")
                .addMigrations(addSyncState, addCorrections)
                .build().also { instance = it }
        }
    }
}
