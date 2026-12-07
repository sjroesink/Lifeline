package ink.roes.lifeline

import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import java.io.File
import java.time.LocalDate
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class OfflineLocationDaysTest {
    private val context = InstrumentationRegistry.getInstrumentation().targetContext
    private val phone = PhoneConnection(context)
    private val credential = "fixture-offline-credential"
    private val first = LocalDate.parse("2004-01-20")
    private val revision = "A".repeat(64)
    private var now = 100L
    private var boot = 5

    private fun cache() = OfflineLocationDays(context, phone, { now }, { boot })

    private fun sample(day: LocalDate) = JSONObject("""
        {"day":"$day","zone":"Europe/Amsterdam","canEditVisitNames":true,"canReuseVisitNames":true,
          "canEditLocationCorrections":true,"canEditVisitPosition":true,"canEraseGoogleRecords":true,
          "canManageManualVisits":true,"canManageManualTrips":true,"google":[
            {"id":"fixture-visit","kind":"visit","placeName":"Fixture offline harbor","latitude":0.6,"longitude":-38,
             "startMs":${day.toEpochDay() * 86_400_000 + 39_600_000},"endMs":${day.toEpochDay() * 86_400_000 + 43_200_000}}
          ]}
    """)

    private fun withPairing(test: () -> Unit) {
        val previousOrigin = phone.origin
        val previousCredential = phone.preferences.getString("credential", null)
        OfflineLocationDays.clear(context)
        phone.preferences.edit().putString("origin", "https://lifeline.invalid").putString("credential", credential).commit()
        try { test() }
        finally {
            OfflineLocationDays.clear(context)
            phone.preferences.edit().putString("origin", previousOrigin).putString("credential", previousCredential).commit()
        }
    }

    @Test
    fun keepsEncryptedCopiesAcrossReopeningAndEvictsTheOldest() = withPairing {
        val store = cache()
        repeat(8) { offset ->
            val day = first.plusDays(offset.toLong())
            assertTrue(store.save(day, revision, credential, sample(day)))
            now++
        }
        val reopened = cache()
        assertEquals(7, reopened.days().size)
        assertNull(reopened.read(first))
        val second = first.plusDays(1)
        val saved = requireNotNull(reopened.read(second))
        assertEquals("Fixture offline harbor", saved.intervals.single().name)
        assertEquals(second, saved.offlineCopy?.day)
        assertFalse(saved.canEditVisitNames || saved.canReuseVisitNames || saved.canEditLocationCorrections ||
            saved.canEditVisitPosition || saved.canEraseGoogleRecords || saved.canManageManualVisits || saved.canManageManualTrips)
        val file = File(context.noBackupFilesDir, "offline-location/$second.snapshot")
        assertFalse(file.readBytes().decodeToString().contains("Fixture offline harbor"))
        val tampered = file.readBytes().also { it[it.lastIndex] = (it.last().toInt() xor 1).toByte() }
        file.writeBytes(tampered)
        assertNull(reopened.read(second))
        assertFalse(file.exists())
    }

    @Test
    fun invalidatesCopiesOnExpiryRebootDeletionAndCredentialChange() = withPairing {
        val store = cache()
        fun save() = assertTrue(store.save(first, revision, credential, sample(first)))
        save()
        store.acceptRevision(revision)
        assertNotNull(store.read(first))
        store.acceptRevision("B".repeat(64))
        assertNull(store.read(first))
        save()
        now += OfflineLocationDays.Lifetime
        assertNull(store.read(first))
        save()
        boot++
        assertTrue(store.days().isEmpty())
        save()
        phone.forgetIfCurrent(credential)
        assertNull(store.read(first))
        assertTrue(File(context.noBackupFilesDir, "offline-location").listFiles().orEmpty().isEmpty())
        assertFalse(store.save(first, revision, credential, sample(first)))
    }
}
