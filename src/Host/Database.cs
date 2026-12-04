using System.Text.Json;
using Dapper;
using Npgsql;

namespace Life;

static class Database
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task Initialize(NpgsqlDataSource db)
    {
        await using var c = await db.OpenConnectionAsync();
        await using var tx = await c.BeginTransactionAsync();
        await c.ExecuteAsync(
            "SELECT pg_advisory_xact_lock(741303); CREATE TABLE IF NOT EXISTS migrations (name text PRIMARY KEY);",
            transaction: tx
        );
        var assembly = typeof(Database).Assembly;
        foreach (
            var name in assembly.GetManifestResourceNames().Where(n => n.EndsWith(".sql")).Order()
        )
        {
            if (
                await c.ExecuteScalarAsync<bool>(
                    "SELECT EXISTS(SELECT FROM migrations WHERE name=@name)",
                    new { name },
                    tx
                )
            )
                continue;
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            await c.ExecuteAsync(await reader.ReadToEndAsync(), transaction: tx);
            await c.ExecuteAsync("INSERT INTO migrations VALUES (@name)", new { name }, tx);
        }
        foreach (var type in Catalog.StoredVersions)
            await c.ExecuteAsync(
                "INSERT INTO entry_types VALUES (@key,@version,@label,CAST(@fields AS jsonb)) ON CONFLICT DO NOTHING",
                new
                {
                    type.Key,
                    type.Version,
                    type.Label,
                    fields = JsonSerializer.Serialize(type.Fields, Json),
                },
                tx
            );
        await tx.CommitAsync();
    }

    public static async Task<IResult> List(NpgsqlDataSource db, string query, object? args = null)
    {
        await using var c = await db.OpenConnectionAsync();
        return await List(c, query, args);
    }

    internal static async Task<IResult> List(NpgsqlConnection c, string query, object? args, NpgsqlTransaction? tx = null)
    {
        var rows = await c.QuerySingleAsync<string>(
            "SELECT COALESCE(jsonb_agg(to_jsonb(r)),'[]')::text FROM (" + query + ") r",
            args, tx
        );
        return Results.Text(rows, "application/json");
    }

    public static DateTime Midnight(DateOnly day, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), zone);
}
