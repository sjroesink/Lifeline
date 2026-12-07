using System.Data;
using System.Globalization;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Life;

static class JournalExport
{
    internal const string ArchiveEntry = "journal.json";
    const string Selected = """
        NOT entries.deleted
        AND NOT EXISTS (SELECT FROM erased_entries x WHERE x.id=entries.id)
        AND (@from IS NULL OR (entries.observed_at AT TIME ZONE @zone)::date BETWEEN @from AND @to)
        """;

    internal static IResult Download(DateOnly? from, DateOnly? to, NpgsqlDataSource db, TimeZoneInfo zone,
        CancellationToken ct)
    {
        if (from.HasValue != to.HasValue || from > to)
            throw new ArgumentException("Supply both journal export dates in chronological order, or omit both.");
        var filename = from == null ? "lifeline-journal.json" : $"lifeline-journal-{from:yyyy-MM-dd}-{to:yyyy-MM-dd}.json";
        return Results.Stream(async stream =>
        {
            await using var connection = await db.OpenConnectionAsync(ct);
            await using var tx = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            await Write(stream, connection, tx, zone, from, to, ct);
            await tx.CommitAsync(ct);
        }, "application/json", filename);
    }

    internal static async Task Write(Stream stream, NpgsqlConnection connection, NpgsqlTransaction tx,
        TimeZoneInfo zone, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        await using var json = new Utf8JsonWriter(stream);
        json.WriteStartObject();
        json.WriteString("format", "lifeline-journal-1");
        json.WriteString("exportedAt", DateTimeOffset.UtcNow);
        json.WriteString("reportingZone", zone.Id);
        json.WriteString("from", from?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        json.WriteString("to", to?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

        await WriteRows("types", $"""
            SELECT to_jsonb(t)::text FROM entry_types t
            WHERE @from IS NULL OR EXISTS (
                SELECT FROM entries WHERE entries.type=t.key AND entries.type_version=t.version AND {Selected}
            )
            ORDER BY t.key,t.version
            """);
        await WriteRows("entries", $"""
            SELECT row_to_json(entry)::text FROM (
                SELECT {Journal.Projection} FROM entries WHERE {Selected} ORDER BY observed_at,id
            ) entry
            """);
        json.WriteEndObject();
        await json.FlushAsync(ct);

        async Task WriteRows(string name, string sql)
        {
            json.WriteStartArray(name);
            await using var command = new NpgsqlCommand(sql, connection, tx);
            command.Parameters.AddWithValue("from", NpgsqlDbType.Date, (object?)from ?? DBNull.Value);
            command.Parameters.AddWithValue("to", NpgsqlDbType.Date, (object?)to ?? DBNull.Value);
            command.Parameters.AddWithValue("zone", NpgsqlDbType.Text, zone.Id);
            await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, ct);
            while (await reader.ReadAsync(ct))
            {
                json.WriteRawValue(reader.GetString(0));
                if (json.BytesPending >= 65536)
                    await json.FlushAsync(ct);
            }
            json.WriteEndArray();
        }
    }
}
