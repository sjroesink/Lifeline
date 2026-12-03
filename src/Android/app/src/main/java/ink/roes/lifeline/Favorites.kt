package ink.roes.lifeline

import android.content.Context
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import org.json.JSONObject
import java.io.IOException
import java.util.UUID

@Serializable
internal data class FavoriteField(
    val key: String, val label: String, val kind: String, val required: Boolean = false,
    val min: Double? = null, val max: Double? = null, val options: List<String>? = null, val unit: String? = null
) {
    val repeatable get() = kind in setOf("number", "scale", "choice", "text", "bool")
}

@Serializable
internal data class FavoriteType(val key: String, val version: Int, val label: String, val fields: List<FavoriteField>) {
    fun values(inputs: Map<String, String>): JSONObject? {
        val result = JSONObject()
        for (field in fields) {
            val raw = inputs[field.key].orEmpty()
            if (!field.repeatable || raw.isBlank()) {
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
}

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
        return listOf(coffee, water) + ratings + headache
    }

    fun types(): List<FavoriteType> = preferences.getString("types", null)?.let { json.decodeFromString<List<FavoriteType>>(it) } ?: basicTypes()

    fun list(): List<Favorite> = preferences.getString("favorites", null)?.let { json.decodeFromString<List<Favorite>>(it) }
        ?: listOf(Favorite("coffee", context.getString(R.string.coffee), basicTypes().first(),
            JSONObject().put("cups", 1).put("kind", context.getString(R.string.coffee_choice)).toString(), false))

    fun replace(id: String?, name: String, type: FavoriteType, inputs: Map<String, String>, pinned: Boolean) {
        val values = requireNotNull(type.values(inputs))
        require(name.isNotBlank() && name.trim().length <= 50)
        val existing = list()
        require(id == null || existing.any { it.id == id })
        require(!pinned || existing.count { it.id != id && it.pinned } < 3)
        // A changed template gets a fresh action identity, invalidating already delivered intents.
        val next = Favorite(UUID.randomUUID().toString(), name.trim(), type, values.toString(), pinned)
        save(if (id == null) existing + next else existing.map { if (it.id == id) next else it })
    }

    fun remove(id: String) = save(list().filterNot { it.id == id })

    private fun save(items: List<Favorite>) {
        val editor = preferences.edit().putString("favorites", json.encodeToString(items))
        if (items.none { it.pinned }) editor.putBoolean("enabled", false)
        check(editor.commit())
        QuickActions.refresh(context)
    }

    fun enable(): Boolean {
        if (list().none { it.pinned } || !QuickActions.show(context, list().filter { it.pinned })) return false
        check(preferences.edit().putBoolean("enabled", true).commit())
        return true
    }

    fun disable() {
        check(preferences.edit().putBoolean("enabled", false).commit())
        QuickActions.refresh(context)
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
        if (reply.status != 200) throw IOException("Could not read the journal definitions.")
        val types = json.decodeFromString<List<FavoriteType>>(reply.body.getJSONArray("types").toString())
            .filter { it.fields.none { f -> f.required && !f.repeatable } }
        require(types.isNotEmpty())
        check(preferences.edit().putString("types", json.encodeToString(types)).commit())
    }
}
