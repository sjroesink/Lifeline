using System.Text.Json;
using Dapper;
using Npgsql;

namespace Life;

sealed record RecipeQuery(string? Name, DateTimeOffset? BeforeAt = null, Guid? BeforeId = null);
sealed record RecipeSummary(Guid Id, string Name, DateTime ObservedAt, double Servings);
sealed record RecipePage(RecipeSummary[] Recipes, bool HasMore);
sealed record RecipeBatch(Guid EntryId, string Name, double BatchServings, JsonElement Ingredients);

static class Recipes
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapPost("/recipes/search", Search).Produces<RecipePage>().Produces(400);
        api.MapGet("/recipes/{id:guid}", Get).Produces<RecipeBatch>().Produces(404);
    }

    static async Task<RecipePage> Search(RecipeQuery query, NpgsqlDataSource db, CancellationToken ct)
    {
        var term = query.Name?.Trim() ?? "";
        if (term.Length > 200 || term.Contains('\0') || query.BeforeAt.HasValue != query.BeforeId.HasValue)
            throw new ArgumentException("Provide a recipe name of at most 200 characters and a complete page cursor.");
        await using var connection = await db.OpenConnectionAsync(ct);
        var rows = (await connection.QueryAsync<RecipeSummary>(new CommandDefinition("""
            SELECT id, values_json->>'name' AS Name, observed_at AS ObservedAt,
                (values_json->>'servings')::double precision AS Servings
            FROM entries WHERE type='journal.recipe' AND NOT deleted
                AND strpos(lower(values_json->>'name'),lower(@term)) > 0
                AND (CAST(@before AS timestamptz) IS NULL OR (observed_at,id)<(@before,@id))
            ORDER BY observed_at DESC,id DESC LIMIT 13
            """, new { term, before = query.BeforeAt?.UtcDateTime, id = query.BeforeId }, cancellationToken: ct))).AsList();
        return new(rows.Take(12).ToArray(), rows.Count > 12);
    }

    static async Task<IResult> Get(Guid id, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        var payload = await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
            SELECT values_json::text FROM entries WHERE id=@id AND type='journal.recipe' AND NOT deleted
            """, new { id }, cancellationToken: ct));
        if (payload == null) return Results.NotFound();
        using var document = JsonDocument.Parse(payload);
        var row = document.RootElement;
        return Results.Ok(new RecipeBatch(id, row.GetProperty("name").GetString()!,
            row.GetProperty("servings").GetDouble(), row.GetProperty("ingredients").Clone()));
    }
}
