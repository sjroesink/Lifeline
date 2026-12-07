package ink.roes.lifeline

import android.content.Context
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonPrimitive
import org.json.JSONObject
import java.io.IOException
import java.time.ZoneId
import java.util.UUID

@Serializable
internal data class FavoriteField(
    val key: String, val label: String, val kind: String, val required: Boolean = false,
    val min: Double? = null, val max: Double? = null, val options: List<String>? = null, val unit: String? = null,
    val defaultValue: JsonPrimitive? = null
) {
    val repeatable get() = kind in setOf("number", "scale", "choice", "text", "bool")
    val manuallyEditable get() = repeatable || kind in setOf("date", "time", "ingredients")
}

@Serializable
internal data class FavoriteType(val key: String, val version: Int, val label: String, val fields: List<FavoriteField>,
    val dayConfirmation: Boolean = false) {
    val isDayConfirmation get() = dayConfirmation || key in setOf("complete", "journal.food_complete", "journal.headache_free", "journal.symptom_free")

    fun defaultInputs(manual: Boolean = false) = fields.filter { if (manual) it.manuallyEditable else it.repeatable }.mapNotNull { field ->
        field.defaultValue?.let { field.key to it.content }
    }.toMap()

    fun values(inputs: Map<String, String>, structured: Map<String, Any> = emptyMap()): JSONObject? {
        val result = JSONObject()
        for (field in fields) {
            val raw = inputs[field.key].orEmpty()
            if (!field.repeatable) {
                val value = structured[field.key]
                if (value != null) result.put(field.key, value) else if (field.required) return null
                continue
            }
            if (raw.isBlank()) {
                if (field.required) return null
                continue
            }
            val value: Any = when (field.kind) {
                "number", "scale" -> {
                    val number = raw.trim().replace(',', '.').toDoubleOrNull() ?: return null
                    if (!number.isFinite() || field.min?.let { number < it } == true ||
                        field.max?.let { number > it } == true || field.kind == "scale" && number % 1 != 0.0) return null
                    number
                }
                "choice" -> raw.takeIf { it in field.options.orEmpty() } ?: return null
                "bool" -> raw.toBooleanStrictOrNull() ?: return null
                else -> raw.takeIf { it.length <= 8000 } ?: return null
            }
            result.put(field.key, value)
        }
        return result
    }
}

@Serializable
internal data class Favorite(val id: String, val name: String, val type: FavoriteType, val valuesJson: String, val pinned: Boolean) {
    fun entry() = PendingEntry.create(type.key, type.version, valuesJson).copy(schemaJson = Json.encodeToString(type))

    fun summary(context: Context): String {
        val obj = runCatching { JSONObject(valuesJson) }.getOrNull() ?: return type.label
        val parts = mutableListOf<String>()
        for (field in type.fields) {
            if (!obj.has(field.key) || obj.isNull(field.key)) continue
            val raw = obj.get(field.key)
            val text = when {
                field.kind == "bool" -> context.getString(if (raw == true || raw.toString() == "true") R.string.yes else R.string.no)
                field.kind == "scale" && field.max != null -> "${formatNumber(raw)} / ${formatNumber(field.max)}"
                raw is Number -> {
                    val unitLabel = when {
                        field.unit != null -> field.unit
                        field.key == "cups" -> if (raw.toDouble() == 1.0) context.getString(R.string.cup_single)
                            else field.label.lowercase()
                        else -> null
                    }
                    listOfNotNull(formatNumber(raw), unitLabel).joinToString(" ")
                }
                else -> raw.toString()
            }
            if (text.isNotBlank()) parts.add(text)
        }
        return parts.joinToString(" · ").ifBlank { type.label }
    }

    private fun formatNumber(value: Any): String {
        val number = (value as? Number)?.toDouble() ?: return value.toString()
        return if (number % 1.0 == 0.0) number.toLong().toString() else number.toString()
    }
}

internal data class FavoriteTemplate(
    val name: String,
    val type: FavoriteType,
    val inputs: Map<String, String>,
    val previewSummary: String,
)

internal class Favorites(private val context: Context) {
    val preferences = context.getSharedPreferences("quick_favorites", Context.MODE_PRIVATE)
    private val json = Json { ignoreUnknownKeys = true }
    val enabled get() = preferences.getBoolean("enabled", false)

    private fun basicTypes(): List<FavoriteType> {
        val coffee = FavoriteType("coffee", 1, context.getString(R.string.coffee), listOf(
            FavoriteField("cups", context.getString(R.string.cups), "number", true, 0.05, 100.0),
            FavoriteField("kind", context.getString(R.string.drink_kind), "choice", true,
                options = listOf(R.string.coffee_choice, R.string.decaf_choice, R.string.unknown_choice).map(context::getString))))
        val water = FavoriteType("water", 1, context.getString(R.string.water), listOf(
            FavoriteField("ml", context.getString(R.string.amount), "number", true, 1.0, 10000.0, unit = "ml")))
        val ratings = listOf("energy" to R.string.checkin_energy, "mood" to R.string.checkin_mood).map { (key, label) ->
            FavoriteType(key, 2, context.getString(label), listOf(FavoriteField("score", context.getString(label), "scale", true, 1.0, 5.0),
                FavoriteField("end", context.getString(R.string.checkin_end), "time")))
        }
        val headache = FavoriteType("headache", 1, context.getString(R.string.checkin_headache), listOf(
            FavoriteField("severity", context.getString(R.string.checkin_severity), "choice", true,
                options = listOf(R.string.checkin_mild, R.string.checkin_moderate, R.string.checkin_severe).map(context::getString)),
            FavoriteField("end", context.getString(R.string.checkin_end), "time")))
        val note = FavoriteType("note", 1, context.getString(R.string.journal_note), listOf(
            FavoriteField("text", context.getString(R.string.journal_note_text), "text", true)))
        return listOf(coffee, water) + ratings + headache + note
    }

    private fun catalog(): List<FavoriteType> = preferences.getString("types", null)?.let { json.decodeFromString<List<FavoriteType>>(it) } ?: basicTypes()

    fun types() = catalog().filter { type -> type.fields.none { it.required && !it.repeatable } }

    fun manualTypes() = catalog().filter { type -> type.fields.none { it.required && !it.manuallyEditable } }

    fun installationZone(): ZoneId? = preferences.getString("journal_zone", null)?.let { runCatching { ZoneId.of(it) }.getOrNull() }

    fun list(): List<Favorite> = preferences.getString("favorites", null)?.let { json.decodeFromString<List<Favorite>>(it) }
        ?: listOf(Favorite("coffee", context.getString(R.string.coffee), basicTypes().first(),
            JSONObject().put("cups", 1).put("kind", context.getString(R.string.coffee_choice)).toString(), false))

    fun pinned(): List<Favorite> = list().filter { it.pinned }

    fun starterTemplates(availableTypes: List<FavoriteType> = types()): List<FavoriteTemplate> {
        val byKey = availableTypes.associateBy { it.key }
        val result = mutableListOf<FavoriteTemplate>()
        byKey["coffee"]?.let { type ->
            val kind = type.fields.find { it.key == "kind" }?.options?.firstOrNull() ?: context.getString(R.string.coffee_choice)
            val inputs = mapOf("cups" to "1", "kind" to kind)
            if (type.values(inputs) != null) {
                result.add(FavoriteTemplate(context.getString(R.string.template_coffee), type, inputs, "1 · $kind"))
            }
        }
        byKey["water"]?.let { type ->
            val glass = mapOf("ml" to "250")
            if (type.values(glass) != null) {
                result.add(FavoriteTemplate(context.getString(R.string.template_water_glass), type, glass, "250 ml"))
            }
            val bottle = mapOf("ml" to "500")
            if (type.values(bottle) != null) {
                result.add(FavoriteTemplate(context.getString(R.string.template_water_bottle), type, bottle, "500 ml"))
            }
        }
        byKey["energy"]?.let { type ->
            val inputs = mapOf("score" to "4")
            if (type.values(inputs) != null) {
                result.add(FavoriteTemplate(context.getString(R.string.template_energy_high), type, inputs, "4 / 5"))
            }
        }
        byKey["mood"]?.let { type ->
            val inputs = mapOf("score" to "4")
            if (type.values(inputs) != null) {
                result.add(FavoriteTemplate(context.getString(R.string.template_mood_good), type, inputs, "4 / 5"))
            }
        }
        byKey["headache"]?.let { type ->
            val mild = type.fields.find { it.key == "severity" }?.options?.firstOrNull() ?: context.getString(R.string.checkin_mild)
            val inputs = mapOf("severity" to mild)
            if (type.values(inputs) != null) {
                result.add(FavoriteTemplate(context.getString(R.string.template_headache_mild), type, inputs, mild))
            }
        }
        return result
    }

    fun replace(id: String?, name: String, type: FavoriteType, inputs: Map<String, String>, pinned: Boolean) {
        val values = requireNotNull(type.values(inputs))
        require(name.isNotBlank() && name.trim().length <= 50)
        val existing = list()
        require(id == null || existing.any { it.id == id })
        require(!pinned || existing.count { it.id != id && it.pinned } < MAX_LOCKSCREEN_PINS)
        // A changed template gets a fresh action identity, invalidating already delivered intents.
        val next = Favorite(UUID.randomUUID().toString(), name.trim(), type, values.toString(), pinned)
        save(if (id == null) existing + next else existing.map { if (it.id == id) next else it })
    }

    fun togglePin(id: String): Boolean {
        val existing = list()
        val target = existing.find { it.id == id } ?: return false
        val nextPinned = !target.pinned
        if (nextPinned && existing.count { it.id != id && it.pinned } >= MAX_LOCKSCREEN_PINS) return false
        // Generate a fresh action identity so stale notification intents cannot fire after unpin/repin.
        val updated = target.copy(id = UUID.randomUUID().toString(), pinned = nextPinned)
        save(existing.map { if (it.id == id) updated else it })
        return true
    }

    fun move(id: String, delta: Int): Boolean {
        if (delta == 0) return false
        val existing = list().toMutableList()
        val index = existing.indexOfFirst { it.id == id }
        val target = index + delta
        if (index < 0 || target !in existing.indices) return false
        val item = existing.removeAt(index)
        existing.add(target, item)
        save(existing)
        return true
    }

    fun remove(id: String) = save(list().filterNot { it.id == id })

    private fun save(items: List<Favorite>) {
        val editor = preferences.edit().putString("favorites", json.encodeToString(items))
        if (items.none { it.pinned }) editor.putBoolean("enabled", false)
        check(editor.commit())
        QuickActions.refresh(context)
        LockScreenTiles.refreshAll(context)
        LockScreenWidget.refreshAll(context)
    }

    fun enable(): Boolean {
        if (list().none { it.pinned } || !QuickActions.show(context, list().filter { it.pinned })) return false
        check(preferences.edit().putBoolean("enabled", true).commit())
        LockScreenTiles.refreshAll(context)
        LockScreenWidget.refreshAll(context)
        return true
    }

    fun disable() {
        check(preferences.edit().putBoolean("enabled", false).commit())
        QuickActions.refresh(context)
        LockScreenTiles.refreshAll(context)
        LockScreenWidget.refreshAll(context)
    }

    fun adoptVisibleCoffee() {
        if (preferences.contains("enabled") || preferences.contains("favorites")) return
        val coffee = list().single().copy(pinned = true)
        check(preferences.edit().putString("favorites", json.encodeToString(listOf(coffee))).putBoolean("enabled", true).commit())
    }

    fun refreshTypes() {
        val phone = PhoneConnection(context)
        val encrypted = phone.preferences.getString("credential", null) ?: throw IOException("Pair a phone first.")
        val reply = MobileApi.definitions(requireNotNull(phone.origin), phone.readToken(encrypted))
        if (reply.status == 401) phone.forgetIfCurrent(encrypted)
        if (reply.status != 200 || phone.preferences.getString("credential", null) != encrypted)
            throw IOException("Could not read the journal definitions.")
        val types = json.decodeFromString<List<FavoriteType>>(reply.body.getJSONArray("types").toString())
        require(types.isNotEmpty())
        val zone = reply.body.optString("zone").takeIf { it.isNotBlank() }
        check(preferences.edit().putString("types", json.encodeToString(types)).putString("journal_zone", zone).commit())
    }

    companion object {
        const val MAX_LOCKSCREEN_PINS = 3
    }
}
