using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.DataProtection;
using Npgsql;

namespace Life;

sealed record EventSearch(DateOnly From, DateOnly To, string? Type = null, string? Text = null,
    bool IncludeValues = false, int PageSize = 20, string? Cursor = null);
sealed record JournalEvent(Guid Id, string Type, int TypeVersion, string Label, DateTime ObservedAt,
    string Zone, JsonElement? Values, bool ValuesTooLarge);
sealed record EventPage(string Zone, List<JournalEvent> Events, string? NextCursor);

static class JournalSearch
{
    internal const string Matches = """
        (@type='' OR e.type=@type)
        AND (@term='' OR strpos(lower(t.label),lower(@term)) > 0 OR EXISTS (
            SELECT FROM jsonb_path_query(e.values_json, 'strict $.** ? (@.type() == "string")') AS v
            WHERE strpos(lower(v #>> '{}'), lower(@term)) > 0))
        """;
    sealed record Position(DateTime At, Guid Id);
    sealed record Row(Guid Id, string Type, int TypeVersion, string Label, DateTime ObservedAt,
        string Zone, string? Payload, bool ValuesTooLarge);

    internal static async Task<EventPage> Read(EventSearch request, TimeZoneInfo zone,
        IDataProtectionProvider protection, NpgsqlDataSource db, CancellationToken ct)
    {
        PeriodReports.ValidateRange(request.From, request.To);
        var term = request.Text?.Trim() ?? "";
        var type = request.Type?.Trim() ?? "";
        if (request.From.Year < 1990 || request.To == DateOnly.MaxValue ||
            term.Length > 200 || type.Length > 100 || term.Contains('\0') || type.Contains('\0') ||
            request.PageSize is < 1 or > 50)
            throw new ArgumentException("Select a valid event period, filter and page size (1–50).");
        var selection = JsonSerializer.Serialize(new { request.From, request.To, type, term, request.IncludeValues, zone.Id });
        var protector = protection.CreateProtector("journal-search-v1", selection);
        var position = request.Cursor == null ? null : Decode(protector, request.Cursor);
        var args = new DynamicParameters(new
        {
            start = Database.Midnight(request.From, zone),
            end = Database.Midnight(request.To.AddDays(1), zone),
            type, term, request.IncludeValues, limit = request.PageSize + 1,
        });
        var after = "";
        if (position != null)
        {
            after = " AND (e.observed_at, e.id) < (@at, @id)";
            args.Add("at", position.At);
            args.Add("id", position.Id);
        }
        await using var connection = await db.OpenConnectionAsync(ct);
        var rows = await connection.QueryAsync<Row>(new CommandDefinition($"""
            SELECT e.id, e.type, e.type_version AS TypeVersion, t.label, e.observed_at AS ObservedAt, e.zone,
                CASE WHEN @includeValues AND octet_length(e.values_json::text) <= 32768
                    THEN e.values_json::text END AS Payload,
                (@includeValues AND octet_length(e.values_json::text) > 32768) AS ValuesTooLarge
            FROM entries e JOIN entry_types t ON t.key=e.type AND t.version=e.type_version
            WHERE NOT e.deleted AND e.observed_at >= @start AND e.observed_at < @end
                AND {Matches}
            """ + after + " ORDER BY e.observed_at DESC, e.id DESC LIMIT @limit", args, cancellationToken: ct));
        var events = new List<JournalEvent>();
        string? next = null;
        var payloadBytes = 0;
        foreach (var row in rows)
        {
            var bytes = row.Payload == null ? 0 : Encoding.UTF8.GetByteCount(row.Payload);
            if (events.Count == request.PageSize || payloadBytes + bytes > 60000)
            {
                var last = events[^1];
                next = protector.Protect(JsonSerializer.Serialize(new Position(last.ObservedAt, last.Id)));
                break;
            }
            payloadBytes += bytes;
            events.Add(new(row.Id, row.Type, row.TypeVersion, row.Label, row.ObservedAt, row.Zone,
                row.Payload == null ? null : JsonSerializer.Deserialize<JsonElement>(row.Payload), row.ValuesTooLarge));
        }
        return new(zone.Id, events, next);
    }

    static Position Decode(IDataProtector protector, string cursor)
    {
        if (cursor.Length is > 0 and <= 4096)
        {
            try
            {
                var position = JsonSerializer.Deserialize<Position>(protector.Unprotect(cursor));
                if (position?.At.Kind == DateTimeKind.Utc)
                    return position;
            }
            catch (CryptographicException) { }
            catch (JsonException) { }
        }
        throw new ArgumentException("Invalid cursor for this event search.");
    }
}
