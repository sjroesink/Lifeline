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

    static object EntrySchema(EntryType entryType) =>
        new
        {
            type = "object",
            properties = new
            {
                status = new
                {
                    type = "string",
                    @enum = new[] { "observed", "negated", "planned", "hypothetical" },
                },
                type = new { type = "string", @enum = new[] { entryType.Key } },
                fragment = new { type = "string" },
                values = new
                {
                    type = "object",
                    properties = entryType.Fields.ToDictionary(f => f.Key, FieldSchema),
                    additionalProperties = false,
                },
                observedAt = new { type = new[] { "string", "null" } },
            },
            required = new[] { "status", "type", "fragment", "values", "observedAt" },
            additionalProperties = false,
        };

    internal static readonly EntryType[] Types = Catalog.Builtins
        .Where(t => !Catalog.IsDayConfirmation(t.Key))
        .Select(t => t with { Fields = t.Fields.Where(f => f.Kind != "recipe").ToArray() })
        .ToArray();

    internal static readonly object Format = For(
        Types,
        24
    );
    internal static readonly object MealFormat = For(
        Types.Where(t => t.Key == "meal"),
        1
    );

    static object For(IEnumerable<EntryType> types, int maximum) =>
        new
        {
            type = "object",
            properties = new
            {
                entries = new
                {
                    type = "array",
                    maxItems = maximum,
                    items = new { anyOf = types.Select(EntrySchema).ToArray() },
                },
            },
            required = new[] { "entries" },
            additionalProperties = false,
        };
}
