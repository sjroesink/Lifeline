namespace Life;

static class DraftSchema
{
    static object FieldSchema(Field field) =>
        field.Kind switch
        {
            "choice" => new { type = "string", @enum = field.Options },
            "number" => new { type = "number" },
            "scale" => new { type = "integer" },
            "bool" => new { type = "boolean" },
            "ingredients" => new
            {
                type = "array",
                items = new
                {
                    type = "object",
                    properties = new
                    {
                        name = new { type = "string" },
                        grams = new { type = "number" },
                    },
                    required = new[] { "name" },
                    additionalProperties = false,
                },
            },
            _ => new { type = "string" },
        };

    static object EntrySchema(EntryType entryType, bool photo) =>
        new
        {
            type = "object",
            properties = new
            {
                status = new
                {
                    type = "string",
                    @enum = photo
                        ? new[] { "observed" }
                        : new[] { "observed", "other_person", "negated", "planned", "hypothetical" },
                },
                type = new { type = "string", @enum = new[] { entryType.Key } },
                fragment = new { type = "string" },
                timeQuote = new { type = new[] { "string", "null" } },
                values = new
                {
                    type = "object",
                    properties = entryType.Fields.ToDictionary(f => f.Key, FieldSchema),
                    additionalProperties = false,
                },
                observedAt = new
                {
                    type = new[] { "string", "null" },
                    pattern = "^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}$",
                },
            },
            required = new[] { "status", "type", "fragment", "values", "timeQuote", "observedAt" },
            additionalProperties = false,
        };

    internal static readonly EntryType[] Types = Catalog.Builtins
        .Where(t => !Catalog.IsDayConfirmation(t.Key))
        .Select(t => t with { Fields = t.Fields.Where(f => f.Kind != "recipe").ToArray() })
        .ToArray();

    internal static readonly object Format = For(Types, 24, false);
    internal static readonly object MealFormat = For(
        Types.Where(t => t.Key == "meal"),
        1,
        true
    );

    static object For(IEnumerable<EntryType> types, int maximum, bool photo) =>
        new
        {
            type = "object",
            properties = new
            {
                entries = new
                {
                    type = "array",
                    maxItems = maximum,
                    items = new { anyOf = types.Select(t => EntrySchema(t, photo)).ToArray() },
                },
            },
            required = new[] { "entries" },
            additionalProperties = false,
        };
}
