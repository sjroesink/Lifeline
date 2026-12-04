using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Life;

record Field(
    string Key,
    string Label,
    string Kind,
    bool Required = false,
    double? Min = null,
    double? Max = null,
    string[]? Options = null,
    string? Unit = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? DefaultValue = null
);

record EntryType(string Key, string Label, Field[] Fields, int Version = 1);

static class Catalog
{
    internal static bool IsDayConfirmation(string key) =>
        key is "complete" or "journal.food_complete" or "journal.headache_free" or "journal.symptom_free";

    internal static readonly EntryType[] Builtins =
    [
        new(
            "coffee",
            JournalLabels.Get("Coffee"),
            [
                new("cups", JournalLabels.Get("Cups"), "number", true, 0.05, 100),
                new(
                    "kind",
                    JournalLabels.Get("Kind"),
                    "choice",
                    true,
                    Options:
                    [
                        JournalLabels.Get("Caffeinated"),
                        JournalLabels.Get("Decaffeinated"),
                        JournalLabels.Get("Unknown"),
                    ]
                ),
            ]
        ),
        new(
            "tea",
            JournalLabels.Get("Tea"),
            [
                new("cups", JournalLabels.Get("Cups"), "number", true, 0.05, 100),
                new(
                    "kind",
                    JournalLabels.Get("Kind"),
                    "choice",
                    true,
                    Options:
                    [
                        JournalLabels.Get("Caffeinated"),
                        JournalLabels.Get("Decaffeinated"),
                        JournalLabels.Get("Unknown"),
                    ]
                ),
            ]
        ),
        new(
            "water",
            JournalLabels.Get("Water"),
            [new("ml", JournalLabels.Get("Amount"), "number", true, 1, 10000, Unit: "ml")]
        ),
        new(
            "caffeine",
            JournalLabels.Get("Caffeine"),
            [new("mg", JournalLabels.Get("Amount"), "number", true, 0.01, 10000, Unit: "mg")]
        ),
        Meal(2),
        new(
            "journal.recipe",
            JournalLabels.Get("Recipe prepared"),
            [
                new("name", JournalLabels.Get("Recipe name"), "text", true),
                new("servings", JournalLabels.Get("Batch servings"), "number", true, 0.01, 1000),
                new("ingredients", JournalLabels.Get("Ingredients"), "ingredients", true),
                new("method", JournalLabels.Get("Preparation notes"), "text"),
            ]
        ),
        CheckInRating("mood", "Mood", 2),
        new(
            "medication",
            JournalLabels.Get("Medication"),
            [
                new("name", JournalLabels.Get("Name"), "text", true),
                new("dose", JournalLabels.Get("Dose and unit"), "text", true),
            ]
        ),
        new(
            "symptom",
            JournalLabels.Get("Physical symptom"),
            [
                new("name", JournalLabels.Get("Symptom"), "text", true),
                new("severity", JournalLabels.Get("Severity"), "scale", true, 1, 5),
                new("end", JournalLabels.Get("End time"), "time"),
            ]
        ),
        new(
            "alcohol",
            JournalLabels.Get("Alcohol"),
            [
                new("glasses", JournalLabels.Get("Glasses"), "number", true, 0.05, 100),
                new(
                    "ml",
                    JournalLabels.Get("Volume per glass"),
                    "number",
                    false,
                    1,
                    2000,
                    Unit: "ml"
                ),
                new(
                    "abv",
                    JournalLabels.Get("Alcohol by volume"),
                    "number",
                    false,
                    0,
                    100,
                    Unit: "%"
                ),
            ]
        ),
        new(
            "headache",
            JournalLabels.Get("Headache"),
            [
                new(
                    "severity",
                    JournalLabels.Get("Severity"),
                    "choice",
                    true,
                    Options:
                    [
                        JournalLabels.Get("Mild"),
                        JournalLabels.Get("Moderate"),
                        JournalLabels.Get("Severe"),
                    ]
                ),
                new("end", JournalLabels.Get("End time"), "time"),
            ]
        ),
        CheckInRating("energy", "Energy", 2),
        Rating("journal.concentration", "Concentration"),
        Rating("journal.stress", "Perceived stress"),
        Rating("journal.motivation", "Motivation"),
        Rating("journal.fatigue", "Fatigue"),
        Rating("journal.pain", "Pain"),
        Rating("journal.workload", "Workload"),
        Period("journal.illness", "Illness"),
        Period("journal.vacation", "Vacation"),
        new(
            "journal.supplement",
            JournalLabels.Get("Supplement"),
            [
                new("name", JournalLabels.Get("Name"), "text", true),
                new("dose", JournalLabels.Get("Dose and unit"), "text"),
            ]
        ),
        new(
            "journal.event",
            JournalLabels.Get("Special event"),
            [new("name", JournalLabels.Get("Description"), "text", true)]
        ),
        new(
            "note",
            JournalLabels.Get("Note"),
            [new("text", JournalLabels.Get("Text"), "text", true)]
        ),
        DayConfirmation("complete", "Beverage log complete"),
        DayConfirmation("journal.food_complete", "Food and ingredient log complete"),
        DayConfirmation("journal.headache_free", "Headache-free day"),
        new("journal.symptom_free", JournalLabels.Get("Day without a named symptom"), [
            new("name", JournalLabels.Get("Symptom"), "text", true),
            new("day", JournalLabels.Get("Confirmed day"), "date", true),
        ]),
    ];

    internal static IEnumerable<EntryType> StoredVersions =>
        Builtins.Append(Meal(1)).Append(CheckInRating("energy", "Energy", 1)).Append(CheckInRating("mood", "Mood", 1));

    static EntryType Meal(int version)
    {
        Field[] fields = [
            new("name", JournalLabels.Get("Description"), "text", true),
            new("moment", JournalLabels.Get("Kind"), "choice", true, Options: [
                JournalLabels.Get("Breakfast"), JournalLabels.Get("Lunch"),
                JournalLabels.Get("Dinner"), JournalLabels.Get("Snack"),
            ]),
            new("ingredients", JournalLabels.Get("Ingredients"), "ingredients"),
        ];
        return new("meal", JournalLabels.Get("Meal or snack"), version == 1 ? fields
            : [.. fields, new("recipe", JournalLabels.Get("Recipe portion"), "recipe")], version);
    }

    static EntryType CheckInRating(string key, string label, int version)
    {
        var score = new Field("score", JournalLabels.Get(label), "scale", true, 1, 5);
        return new(key, JournalLabels.Get(label),
            version == 1 ? [score] : [score, new("end", JournalLabels.Get("End time"), "time")], version);
    }

    static EntryType DayConfirmation(string key, string label) =>
        new(
            key,
            JournalLabels.Get(label),
            [new("day", JournalLabels.Get("Confirmed day"), "date", true)]
        );

    // Dotted keys are outside the custom type namespace, including on upgraded installations.
    static EntryType Rating(string key, string label) =>
        new(
            key,
            JournalLabels.Get(label),
            [new("score", JournalLabels.Get("Rating (1 low to 5 high)"), "scale", true, 1, 5)]
        );

    static EntryType Period(string key, string label) =>
        new(
            key,
            JournalLabels.Get(label),
            [
                new("name", JournalLabels.Get("Description"), "text"),
                new("last_day", JournalLabels.Get("Last day (inclusive)"), "date"),
            ]
        );

    public static void ValidateType(EntryType type)
    {
        if (
            type.Key is null
            || !Regex.IsMatch(type.Key, "^[a-z][a-z0-9_]{0,49}$")
            || string.IsNullOrWhiteSpace(type.Label)
            || type.Label.Length > 100
            || type.Fields is not { Length: > 0 and <= 24 }
            || type.Fields.Select(f => f.Key).Distinct().Count() != type.Fields.Length
        )
            throw new ArgumentException("Check the type name and fields.");
        foreach (var f in type.Fields)
        {
            if (
                f.Key is null
                || !Regex.IsMatch(f.Key, "^[a-z][a-z0-9_]{0,49}$")
                || string.IsNullOrWhiteSpace(f.Label)
                || f.Label.Length > 100
                || f.Kind
                    is not ("number" or "scale" or "choice" or "text" or "bool" or "time" or "date")
                || f.Min > f.Max
                || (
                    f.Kind == "choice"
                    && (
                        f.Options is not { Length: > 0 and <= 100 }
                        || f.Options.Any(string.IsNullOrWhiteSpace)
                    )
                )
            )
                throw new ArgumentException("Invalid field definition.");
            if (f.DefaultValue is { } value && !Accepts(f, value))
                throw new ArgumentException("The default value must match the field definition.");
        }
    }

    public static void ValidateValues(Field[] fields, JsonElement values)
    {
        if (
            values.ValueKind != JsonValueKind.Object
            || values.EnumerateObject().Any(p => !fields.Any(f => f.Key == p.Name))
        )
            throw new ArgumentException("These values do not match the entry type.");
        foreach (var f in fields)
        {
            if (!values.TryGetProperty(f.Key, out var v) || v.ValueKind == JsonValueKind.Null)
            {
                if (f.Required)
                    throw new ArgumentException(f.Label + " is required.");
                continue;
            }
            if (!Accepts(f, v))
                throw new ArgumentException("Check " + f.Label.ToLowerInvariant() + ".");
        }
    }

    internal static bool Accepts(Field f, JsonElement v)
    {
        var str = v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        return f.Kind switch
        {
            "text" => str is { Length: <= 8000 }
                && (!f.Required || !string.IsNullOrWhiteSpace(str)),
            "choice" => str != null && f.Options!.Contains(str),
            "bool" => v.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "time" => DateTimeOffset.TryParse(str, out _),
            "date" => DateOnly.TryParseExact(str, "yyyy-MM-dd", out _),
            "ingredients" => ValidIngredients(v) && (!f.Required || v.GetArrayLength() > 0),
            "recipe" => ValidRecipe(v),
            _ => v.ValueKind == JsonValueKind.Number
                && v.TryGetDouble(out var n)
                && double.IsFinite(n)
                && !(n < f.Min || n > f.Max)
                && (f.Kind != "scale" || n == Math.Truncate(n)),
        };
    }

    static bool ValidRecipe(JsonElement value)
    {
        var ingredients = value.Child("ingredients");
        return Guid.TryParse(value.String("entryId"), out var id) && id != Guid.Empty
            && value.String("name") is { Length: > 0 and <= 8000 } name && !string.IsNullOrWhiteSpace(name)
            && value.Number("batchServings") is double batch && batch is >= 0.01 and <= 1000
            && value.Number("servings") is double servings && servings >= 0.01 && servings <= batch
            && ValidIngredients(ingredients) && ingredients.GetArrayLength() > 0;
    }

    static bool ValidIngredients(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.Array || v.GetArrayLength() > 100)
            return false;
        foreach (var item in v.EnumerateArray())
        {
            if (string.IsNullOrWhiteSpace(item.String("name")) || item.String("name")!.Length > 150)
                return false;
            var grams = item.Child("grams");
            var hasPortion = grams.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);
            if (
                hasPortion
                && (
                    grams.ValueKind != JsonValueKind.Number
                    || !grams.TryGetDouble(out var weight)
                    || weight is not (> 0 and <= 10000)
                )
            )
                return false;
            var origin = item.Child("portionOrigin");
            if (
                origin.ValueKind != JsonValueKind.Undefined
                && (
                    !hasPortion
                    || item.String("portionOrigin") is not ("measured" or "estimated" or "reported")
                )
            )
                return false;
            var portion = item.Child("portionReference");
            if (portion.ValueKind != JsonValueKind.Undefined && !ValidPortionReference(item, portion))
                return false;
            if (
                item.Child("nutritionOrigin").ValueKind != JsonValueKind.Undefined
                && item.String("nutritionOrigin") is not ("reference" or "estimated")
            )
                return false;
            if (
                item.String("nutritionOrigin") == "reference"
                && string.IsNullOrWhiteSpace(item.String("reference"))
            )
                return false;
            foreach (var key in new[] { "kcal", "protein", "fat", "carbs" })
            {
                var n = item.Child(key);
                if (n.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                    continue;
                if (
                    n.ValueKind != JsonValueKind.Number
                    || !n.TryGetDouble(out var amount)
                    || amount < 0
                    || amount > (key == "kcal" ? 1000 : 100)
                )
                    return false;
            }
        }
        return true;
    }

    static bool ValidPortionReference(JsonElement ingredient, JsonElement portion)
    {
        static bool PositiveId(JsonElement field) =>
            field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out var id) && id > 0;

        if (
            ingredient.String("portionOrigin") != "estimated"
            || ingredient.Number("grams") is not double grams
            || portion.String("source") is not { Length: > 0 and <= 120 } source
            || string.IsNullOrWhiteSpace(source)
            || portion.String("description") is not { Length: > 0 and <= 200 } description
            || string.IsNullOrWhiteSpace(description)
            || !PositiveId(portion.Child("foodId"))
            || !PositiveId(portion.Child("portionId"))
            || portion.Number("referenceAmount") is not double amount
            || portion.Number("referenceGrams") is not double weight
            || portion.Number("quantity") is not double quantity
            || !double.IsFinite(amount) || !double.IsFinite(weight) || !double.IsFinite(quantity)
            || amount <= 0 || weight <= 0 || quantity <= 0
        )
            return false;
        var estimate = Math.Round(quantity / amount * weight * 100, MidpointRounding.AwayFromZero) / 100;
        return grams == estimate;
    }
}
