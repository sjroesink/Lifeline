package ink.roes.lifeline

import androidx.test.ext.junit.runners.AndroidJUnit4
import java.io.StringWriter
import java.time.Instant
import java.time.LocalDate
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class ServerGeoJsonTest {
    @Test
    fun periodMergesOvernightVisitsAndKeepsSeparateTrackDays() {
        val first = LocalDate.parse("2024-10-26")
        val last = first.plusDays(1)
        val arrival = Instant.parse("2024-10-26T21:50:00Z").toEpochMilli()
        val departure = Instant.parse("2024-10-27T00:30:00Z").toEpochMilli()
        val destination = StringWriter()
        val export = ServerPeriodGeoJson(destination, first, last)
        for ((day, time) in listOf(first to arrival, last to departure)) {
            val report = ServerLocationDay.read(day, JSONObject("""
                {"day":"$day","zone":"Europe/Amsterdam","truncated":${day == last},
                 "google":[{"kind":"visit","id":"fixture","startMs":$arrival,"endMs":$departure,
                            "latitude":52,"longitude":5,"placeName":"Fixture café"}],
                 "phone":[{"deviceId":"fixture","sessionId":"fixture","observedAt":$time,"longitude":5,"latitude":52}]}
            """.trimIndent()))
            export.day(day, report)
        }
        assertEquals(R.string.server_location_export_period_truncated, export.finish())
        val json = JSONObject(destination.toString())
        assertEquals(first.toString(), json.getString("from"))
        assertEquals(last.toString(), json.getString("to"))
        assertEquals("Europe/Amsterdam", json.getString("timeZone"))
        assertTrue(json.getBoolean("truncated"))
        assertEquals("[\"$last\"]", json.getJSONArray("truncatedDays").toString())
        val features = json.getJSONArray("features")
        assertEquals(3, features.length())
        val items = List(features.length()) { features.getJSONObject(it).getJSONObject("properties") }
        val visit = items.single { it.getString("kind") == "visit" }
        assertEquals("Fixture café", visit.getString("name"))
        assertEquals("[\"$first\",\"$last\"]", visit.getJSONArray("calendarDays").toString())
        assertEquals("2024-10-26T21:50:00Z", visit.getString("start"))
        assertEquals("2024-10-27T00:30:00Z", visit.getString("end"))
        assertEquals(listOf("[\"$first\"]", "[\"$last\"]"),
            items.filter { it.getString("kind") == "phone" }.map { it.getJSONArray("calendarDays").toString() })
    }

    @Test
    fun dayKeepsCorrectionsAndEvidenceWithoutJoiningGapsOrTripEndpoints() {
        val day = LocalDate.parse("2024-10-27")
        val before = Instant.parse("2024-10-27T00:30:00Z").toEpochMilli()
        val after = Instant.parse("2024-10-27T01:30:00Z").toEpochMilli()
        val report = ServerLocationDay.read(day, JSONObject("""
            {"day":"2024-10-27","zone":"Europe/Amsterdam","truncated":true,"google":[
              {"kind":"trip","id":"fixture-trip","startMs":$before,"endMs":$after,
               "latitude":52,"longitude":5,"endLatitude":53,"endLongitude":6,"category":"IN_TRAIN",
               "tripMode":{"id":"fixture-trip","mode":"bike","revision":"fixture"},
               "startOffsetMinutes":120,"endOffsetMinutes":60},
              {"kind":"visit","id":"fixture-visit","startMs":$before,"endMs":$after,
               "latitude":52,"longitude":5,"placeName":"Fixture source place",
               "visitName":{"id":"fixture-visit","revision":"fixture","name":"Fixture corrected place",
                 "arrivalMs":${before + 600000},"departureMs":$after,"position":{"latitude":52.5,"longitude":5.5}}},
              {"kind":"visit","id":"fixture-unlocated","startMs":$before,"endMs":$after,"placeName":"Fixture unlocated"}],
             "manualVisits":[{"id":"00000000-0000-4000-8000-000000000057","name":"Fixture manual",
               "latitude":52,"longitude":5,"startMs":$before,"endMs":$before,"recordedAt":"2024-10-28T07:00:00Z"}],
             "phone":[
               {"deviceId":"fixture","sessionId":"date-line","observedAt":$before,"longitude":179.5,"latitude":50,"importedGpx":true},
               {"deviceId":"fixture","sessionId":"date-line","observedAt":${before + 120000},"longitude":-179.5,"latitude":51,"importedGpx":true},
               {"deviceId":"fixture","sessionId":"date-line","observedAt":$after,"longitude":2,"latitude":53,"gapBefore":true,"importedGpx":true},
               {"deviceId":"fixture","sessionId":"date-line","observedAt":${after + 30000},"longitude":3,"latitude":54,"mock":true}]}
        """.trimIndent()))
        val json = serverDayGeoJson(day, report)
        assertEquals("FeatureCollection", json.getString("type"))
        assertEquals("Europe/Amsterdam", json.getString("timeZone"))
        assertEquals("2024-10-27", json.getString("day"))
        assertTrue(json.getBoolean("truncated"))
        val features = json.getJSONArray("features")
        val items = List(features.length(), features::getJSONObject)
        fun named(name: String) = items.single { it.getJSONObject("properties").optString("name") == name }
        fun kind(kind: String) = items.single { it.getJSONObject("properties").optString("kind") == kind }
        assertEquals(5, items.size)
        val trip = kind("google-trip")
        assertEquals("MultiPoint", trip.getJSONObject("geometry").getString("type"))
        assertEquals("bike", trip.getJSONObject("properties").getString("travelMode"))
        assertEquals("IN_TRAIN", trip.getJSONObject("properties").getString("sourceTravelMode"))
        assertEquals(60, trip.getJSONObject("properties").getJSONObject("sourceOffsetMinutes").getInt("end"))
        val visit = named("Fixture corrected place")
        assertEquals(5.5, visit.getJSONObject("geometry").getJSONArray("coordinates").getDouble(0), 0.0001)
        val corrected = visit.getJSONObject("properties")
        assertTrue(corrected.getBoolean("positionCorrected"))
        assertEquals("2024-10-27T00:40:00Z", corrected.getString("start"))
        assertEquals("2024-10-27T00:30:00Z", corrected.getString("sourceStart"))
        assertTrue(named("Fixture unlocated").isNull("geometry"))
        val manual = kind("manual-visit").getJSONObject("properties")
        assertEquals("2024-10-28T07:00:00Z", manual.getString("recordedAt"))
        assertFalse(manual.has("end"))
        val track = kind("phone")
        assertEquals("gpx", track.getJSONObject("properties").getString("origin"))
        val shapes = track.getJSONObject("geometry").getJSONArray("geometries")
        val lines = shapes.getJSONObject(0).getJSONArray("coordinates")
        assertEquals(2, lines.length())
        assertEquals(180.0, lines.getJSONArray(0).getJSONArray(1).getDouble(0), 0.0001)
        assertEquals(-180.0, lines.getJSONArray(1).getJSONArray(0).getDouble(0), 0.0001)
        assertEquals("Point", shapes.getJSONObject(1).getString("type"))
        val observations = track.getJSONObject("properties").getJSONArray("observations")
        assertEquals(3, observations.length())
        assertEquals("2024-10-27T00:30:00Z", observations.getJSONObject(0).getString("time"))
        assertEquals("2024-10-27T01:30:00Z", observations.getJSONObject(2).getString("time"))
        assertTrue(observations.getJSONObject(2).getBoolean("gapBefore"))
    }
}
