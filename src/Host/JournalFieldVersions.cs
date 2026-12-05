using System.Text.Json;
using Dapper;
using Npgsql;

namespace Life;

static class JournalFieldVersions
{
    sealed record Definition(int Version, string Fields);

    internal static async Task<Dictionary<int, Field[]>> Load(
        NpgsqlConnection connection, NpgsqlTransaction snapshot, string type, CancellationToken ct)
    {
        var rows = await connection.QueryAsync<Definition>(new CommandDefinition(
            "SELECT version,fields::text FROM entry_types WHERE key=@type", new { type }, snapshot, cancellationToken: ct));
        return rows.ToDictionary(row => row.Version, row => JsonSerializer.Deserialize<Field[]>(row.Fields, Database.Json)!);
    }

    internal static bool SameIdentity(Field field, Field selected) =>
        field.Key == selected.Key && field.Kind == selected.Kind && field.Label == selected.Label
        && (field.Unit ?? "") == (selected.Unit ?? "");
}
