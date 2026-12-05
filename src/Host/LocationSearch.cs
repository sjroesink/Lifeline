using System.Security.Cryptography;
using System.Text.Json;
using System.Data;
using Dapper;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Life;

internal sealed record LocationSearchQuery(string Term, DateOnly? From = null, DateOnly? To = null,
    string? Cursor = null, bool IncludePhoneNames = false);
internal sealed record LocationSearchMatch(string Id, string Name, DateOnly Day, long StartMs, long EndMs);
internal sealed record LocationSearchPage(string Zone, IReadOnlyList<LocationSearchMatch> Visits, string? NextCursor);

internal static class LocationSearch
{
    const int PageSize = 25;
    const int PhoneVisitSearchDays = 31;
    const string Path = "/location-history/search";
    sealed record Row(string Id, string Name, long StartMs, long EndMs);
    sealed record Position(long StartMs, string Id);

    internal static void Map(RouteGroupBuilder owner) =>
        owner.MapPost(Path, Search).WithMetadata(new RequestSizeLimitAttribute(8192)).Produces(400);

    internal static void MapMobile(RouteGroupBuilder mobile) =>
        mobile.MapPost(Path, SearchMobile).WithMetadata(new RequestSizeLimitAttribute(8192)).ExcludeFromDescription();

    static async Task<LocationSearchPage> Search(LocationSearchQuery query, TimeZoneInfo zone,
        IDataProtectionProvider protection, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var result = await Read(query, zone, protection, connection, tx, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    static async Task<IResult> SearchMobile(LocationSearchQuery query, HttpContext context, TimeZoneInfo zone,
        IDataProtectionProvider protection, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var grant = await MobileDevices.Access(context, connection, tx);
        if (grant == null) return Results.Unauthorized();
        if (!grant.LocationHistoryAccess) return Results.StatusCode(403);
        var result = await Read(query, zone, protection, connection, tx, ct);
        await tx.CommitAsync(ct);
        return Results.Ok(result);
    }

    static async Task<LocationSearchPage> Read(LocationSearchQuery query, TimeZoneInfo zone,
        IDataProtectionProvider protection, NpgsqlConnection connection, NpgsqlTransaction tx, CancellationToken ct)
    {
        var term = query.Term?.Trim() ?? "";
        if (term.Length is < 1 or > 160 || term.Any(char.IsControl))
            throw new ArgumentException("Enter a place name of up to 160 characters.");
        var from = query.From ?? new DateOnly(1970, 1, 1);
        var to = query.To ?? new DateOnly(9998, 12, 31);
        var (start, end) = RouteTracks.Bounds(from, to, zone);

        var scope = JsonSerializer.Serialize(new { term, from, to, zone.Id, query.IncludePhoneNames });
        var protector = protection.CreateProtector("location-search-v1", scope);
        var position = query.Cursor == null ? null : Decode(protector, query.Cursor);
        var rows = (await connection.QueryAsync<Row>(new CommandDefinition($"""
            WITH in_scope AS ({GoogleTimelineImport.ScopedRecords}), matches AS (
                SELECT g.id,coalesce(n.name,reused.name,g.place_name) AS name,
                    coalesce(n.arrival_ms,g.start_ms) AS start_ms,coalesce(n.departure_ms,g.end_ms) AS end_ms
                FROM in_scope g
                LEFT JOIN location_visit_names n ON n.google_id=g.id
                LEFT JOIN LATERAL (
                    SELECT CASE WHEN count(DISTINCT seed.name COLLATE "C")=1 THEN min(seed.name) END AS name
                    FROM location_visit_names seed JOIN google_timeline_records origin ON origin.id=seed.google_id
                    WHERE seed.reuse_name AND origin.place_id=g.place_id
                        AND coalesce(seed.departure_ms,seed.end_ms)<=coalesce(n.arrival_ms,g.start_ms)
                ) reused ON g.place_id IS NOT NULL AND n.name IS NULL
                WHERE g.kind='visit' AND (n.arrival_ms IS NULL OR {LocationVisitNames.CorrectedRange} && int8range(@start,@end,'[)'))
                UNION ALL
                SELECT 'named-'||replace(id::text,'-',''),name,coalesce(arrival_ms,start_ms),coalesce(departure_ms,end_ms)
                FROM location_visit_names WHERE @includePhoneNames AND point_id IS NOT NULL AND name IS NOT NULL
                    AND (CASE WHEN arrival_ms IS NULL THEN {LocationVisitNames.Range}
                        ELSE {LocationVisitNames.CorrectedRange} END) && int8range(@start,@end,'[)')
            )
            SELECT id,name,start_ms AS StartMs,end_ms AS EndMs FROM matches
            WHERE strpos(lower(name),lower(@term)) > 0
                AND (CAST(@beforeMs AS bigint) IS NULL OR (start_ms,id COLLATE "C") < (@beforeMs,@beforeId))
            ORDER BY start_ms DESC,id COLLATE "C" DESC LIMIT @limit
            """, new { term, start, end, beforeMs = position?.StartMs, beforeId = position?.Id,
                limit = PageSize + 1, query.IncludePhoneNames }, tx, cancellationToken: ct))).AsList();
        if (query.IncludePhoneNames && query.From != null && query.To != null && to.DayNumber - from.DayNumber < PhoneVisitSearchDays)
        {
            rows.AddRange(await RecognizedPhoneVisits(term, from, to, start, end, position, zone, connection, tx, ct));
            rows = rows.OrderByDescending(row => row.StartMs).ThenByDescending(row => row.Id, StringComparer.Ordinal).ToList();
        }
        var matches = rows.Take(PageSize).Select(row =>
        {
            var insideRange = DateTimeOffset.FromUnixTimeMilliseconds(Math.Max(row.StartMs, start));
            var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(insideRange, zone).Date);
            return new LocationSearchMatch(row.Id, row.Name, day, row.StartMs, row.EndMs);
        }).ToArray();
        var cursor = rows.Count > PageSize
            ? protector.Protect(JsonSerializer.Serialize(new Position(matches[^1].StartMs, matches[^1].Id)))
            : null;
        return new(zone.Id, matches, cursor);
    }

    static async Task<IReadOnlyList<Row>> RecognizedPhoneVisits(string term, DateOnly from, DateOnly to, long start, long end,
        Position? position, TimeZoneInfo zone, NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct)
    {
        var places = await LocationPlaceNames.Read(end, c, tx, ct);
        var latitudes = places.Where(place => place.Latitude != null && place.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
            .Select(place => place.Latitude!.Value).Distinct().ToArray();
        if (places.Count > LocationPlaceNames.MaximumPlaces || latitudes.Length == 0)
            return [];

        var timezone = TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : zone.Id;
        // A 100 m match always falls within 0.001° of the saved latitude. Corrections can move further.
        var candidateDays = await c.QueryAsync<long>(new CommandDefinition("""
            WITH candidate AS (
                SELECT observed_ms AS at_ms FROM route_points
                WHERE observed_ms>=@start AND observed_ms<@end AND NOT mock AND accuracy_meters<=50
                    AND EXISTS (SELECT FROM unnest(@latitudes) lat WHERE latitude BETWEEN lat-0.001 AND lat+0.001)
                UNION ALL
                SELECT greatest(coalesce(arrival_ms,start_ms),@start) FROM location_visit_names
                WHERE point_id IS NOT NULL AND name IS NULL AND corrected_latitude IS NOT NULL
                    AND coalesce(arrival_ms,start_ms)<@end
                    AND greatest(coalesce(departure_ms,end_ms),coalesce(arrival_ms,start_ms)+1)>@start
            )
            SELECT min(at_ms) FROM candidate GROUP BY (to_timestamp(at_ms/1000.0) AT TIME ZONE @timezone)::date
            """, new { start, end, latitudes, timezone }, tx, cancellationToken: ct));
        DateOnly DayAt(long at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(at), zone).Date);
        var matches = new Dictionary<string, Row>();
        foreach (var day in candidateDays.Select(DayAt).Distinct())
        {
            if (day < from || day > to) continue;
            var report = await LocationTimeline.Read(day, null, zone, false, false, false, c, tx, ct, places);
            foreach (var stop in report.PhoneActivity)
            {
                if (stop.ReusedName is not { } name || !name.Contains(term, StringComparison.OrdinalIgnoreCase)) continue;
                var at = stop.VisitName?.ArrivalMs ?? stop.StartMs;
                var until = stop.VisitName?.DepartureMs ?? stop.EndMs;
                if (at >= end || Math.Max(until, at + 1) <= start || DayAt(Math.Max(at, start)) != day) continue;
                if (position != null && (at > position.StartMs ||
                    (at == position.StartMs && StringComparer.Ordinal.Compare(stop.Id, position.Id) >= 0))) continue;
                matches.TryAdd(stop.Id, new(stop.Id, name, at, until));
            }
        }
        return matches.Values.ToArray();
    }

    static Position Decode(IDataProtector protector, string cursor)
    {
        if (cursor.Length is > 0 and <= 4096)
        {
            try
            {
                var position = JsonSerializer.Deserialize<Position>(protector.Unprotect(cursor));
                if (position != null && position.StartMs >= 0 &&
                    (IsVisitId(position.Id) || IsPhoneStopId(position.Id) || LocationVisitNames.IsNameId(position.Id)))
                    return position;
            }
            catch (CryptographicException) { }
            catch (JsonException) { }
        }
        throw new ArgumentException("Invalid cursor for this place search.");
    }

    internal static bool IsVisitId(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
    internal static bool IsPhoneStopId(string? value) => value is { Length: 70 } && value.StartsWith("stop-", StringComparison.Ordinal)
        && value[37] == '-' && Guid.TryParseExact(value.AsSpan(5, 32), "N", out _) && Guid.TryParseExact(value.AsSpan(38), "N", out _);
}
