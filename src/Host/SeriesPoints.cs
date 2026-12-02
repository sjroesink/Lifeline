using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.WebUtilities;
using Npgsql;

namespace Life;

static class SeriesPoints
{
    sealed record Selection(Guid Source, DateOnly Day, string Metric, string? Dataset, string? Unit);
    sealed record Cursor(Selection Selection, DateTime At, string LastDataset);
    sealed record Reading(DateTime At, string Dataset, double? Value, string? State, string Unit);

    const string Filter = """
        FROM points p WHERE source_id=@source AND metric=@metric AND day=@day
            AND (@unit::text IS NULL OR unit=@unit) AND (@dataset::text IS NULL OR dataset=@dataset)
            AND NOT EXISTS(SELECT FROM excluded_days x WHERE x.source_id=p.source_id AND x.day=p.day)
        """;

    internal static async Task<IResult> Read(Guid source, string metric, DateOnly day, string? dataset,
        int? pageSize, string? cursor, HttpRequest request, NpgsqlDataSource db, CancellationToken ct)
    {
        var unit = request.Query.TryGetValue("unit", out var value) ? value.ToString() : null;
        var selection = new Selection(source, day, metric, dataset, unit);
        if (pageSize == null && cursor == null)
            return await Database.List(db, "SELECT observed_at AS at,value,state,unit " + Filter +
                " ORDER BY observed_at,dataset LIMIT 10000", selection);

        var size = pageSize ?? 200;
        if (size is < 1 or > 1000)
            throw new ArgumentException("Select between one and 1,000 measurements per page.");
        var position = cursor == null ? null : Decode(cursor, selection);
        var args = new DynamicParameters(selection);
        args.Add("limit", size + 1);
        var after = "";
        if (position != null)
        {
            after = " AND (observed_at,dataset) > (@at,@lastDataset)";
            args.Add("at", position.At);
            args.Add("lastDataset", position.LastDataset);
        }
        await using var connection = await db.OpenConnectionAsync(ct);
        var rows = (await connection.QueryAsync<Reading>(new CommandDefinition(
            "SELECT observed_at AS at,dataset,value,state,unit " + Filter + after +
            " ORDER BY observed_at,dataset LIMIT @limit", args, cancellationToken: ct))).AsList();
        string? nextCursor = null;
        if (rows.Count > size)
        {
            rows.RemoveAt(size);
            var last = rows[^1];
            nextCursor = WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(
                new Cursor(selection, last.At, last.Dataset)));
        }
        return Results.Ok(new { points = rows, nextCursor });
    }

    static Cursor Decode(string token, Selection selection)
    {
        if (token.Length is > 0 and <= 8192)
        {
            try
            {
                var position = JsonSerializer.Deserialize<Cursor>(WebEncoders.Base64UrlDecode(token));
                if (position?.Selection == selection && position.At.Kind == DateTimeKind.Utc &&
                    !string.IsNullOrEmpty(position.LastDataset))
                    return position;
            }
            catch (FormatException) { }
            catch (JsonException) { }
        }
        throw new ArgumentException("Invalid cursor for this measurement series and day.");
    }
}
