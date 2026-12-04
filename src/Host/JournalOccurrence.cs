using Dapper;
using Npgsql;

namespace Life;

sealed record OccurrenceRequest(string Direction, DateOnly To, DateOnly? From = null, string? Type = null,
    string? Text = null, string? FromClock = null, string? UntilClock = null, bool StrictStart = false);
sealed record OccurrenceEntry(Guid Id, string Type, string Label, DateTime ObservedAt);
sealed record OccurrenceResult(string Zone, OccurrenceEntry? Entry);

static class JournalOccurrence
{
    internal static async Task<OccurrenceResult> Read(OccurrenceRequest request, TimeZoneInfo zone,
        NpgsqlDataSource db, CancellationToken ct)
    {
        var order = request.Direction switch
        {
            "first" => "ASC",
            "last" => "DESC",
            _ => throw new ArgumentException("Choose the first or last occurrence."),
        };
        var type = request.Type?.Trim() ?? "";
        var term = request.Text?.Trim() ?? "";
        if ((type.Length == 0 && term.Length == 0) || type.Length > 100 || term.Length > 200 ||
            type.Contains('\0') || term.Contains('\0') || request.To.Year is < 1990 or > 9998 ||
            request.From?.Year < 1990 || request.From > request.To)
            throw new ArgumentException("Select a journal type or literal text and a valid period.");
        LocalClockWindow.Validate(request.FromClock, request.UntilClock, request.StrictStart);
        await using var connection = await db.OpenConnectionAsync(ct);
        var entry = await connection.QuerySingleOrDefaultAsync<OccurrenceEntry>(new CommandDefinition($"""
            SELECT e.id,e.type,t.label,e.observed_at AS ObservedAt
            FROM entries e JOIN entry_types t ON t.key=e.type AND t.version=e.type_version
            CROSS JOIN LATERAL (SELECT (e.observed_at AT TIME ZONE @zone)::time AS clock,
                (e.observed_at AT TIME ZONE @zone)::date AS day) local
            {LocalClockWindow.Bounds}
            WHERE NOT e.deleted AND {JournalSearch.Matches}
                AND (@from::date IS NULL OR e.observed_at >= ((@from::date-1)::timestamp AT TIME ZONE 'UTC'))
                AND e.observed_at < ((@to::date+2)::timestamp AT TIME ZONE 'UTC')
                AND (@from::date IS NULL OR local.day>=@from) AND local.day<=@to AND {LocalClockWindow.Includes}
            ORDER BY e.observed_at {order},e.id {order} LIMIT 1
            """, new { type, term, request.From, request.To, zone = zone.Id,
                request.FromClock, request.UntilClock, strict = request.StrictStart }, cancellationToken: ct));
        return new(zone.Id, entry);
    }
}
