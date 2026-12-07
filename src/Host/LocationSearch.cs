using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Data;
using Dapper;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Life;

internal sealed record LocationSearchCenter([property: JsonRequired] double Latitude, [property: JsonRequired] double Longitude,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? RadiusMeters = null)
{
    internal int Radius => RadiusMeters ?? LocationPlaceNames.RadiusMeters;
}
internal sealed record LocationSearchQuery(string? Term = null, DateOnly? From = null, DateOnly? To = null,
    string? Cursor = null, bool IncludePhoneNames = false, LocationSearchCenter? Near = null, Guid? SavedPlace = null);
internal sealed record LocationSearchMatch(string Id, string? Name, DateOnly Day, long StartMs, long EndMs);
internal sealed record LocationSearchPage(string Zone, IReadOnlyList<LocationSearchMatch> Visits, string? NextCursor);

internal static class LocationSearch
{
    const int PageSize = 25;
    const int CandidateDaysPerPage = 24;
    const int LegacyPhoneSearchDays = 31;
    const string Path = "/location-history/search";
    internal const string GoogleNameReuse = """
        LEFT JOIN LATERAL (
            SELECT CASE WHEN count(DISTINCT seed.name COLLATE "C")=1 THEN min(seed.name) END AS name
            FROM location_visit_names seed JOIN google_timeline_records origin ON origin.id=seed.google_id
            WHERE seed.reuse_name AND origin.place_id=g.place_id
                AND coalesce(seed.departure_ms,seed.end_ms)<=coalesce(n.arrival_ms,g.start_ms)
        ) reused ON g.place_id IS NOT NULL AND n.name IS NULL
        """;
    internal sealed record Row(string Id, string? Name, long StartMs, long EndMs);
    // A null ID resumes strictly before the first day already checked, even if it had no visits.
    internal sealed record Position(long StartMs, string? Id);

    internal static void Map(RouteGroupBuilder owner) =>
        owner.MapPost(Path, Search).WithMetadata(new RequestSizeLimitAttribute(8192)).Produces(400);

    internal static void MapMobile(RouteGroupBuilder mobile) =>
        mobile.MapPost(Path, SearchMobile).WithMetadata(new RequestSizeLimitAttribute(8192)).ExcludeFromDescription();

    static async Task<LocationSearchPage> Search(LocationSearchQuery query, TimeZoneInfo zone,
        IDataProtectionProvider protection, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var result = await Read(query, true, true, zone, protection, connection, tx, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    static async Task<IResult> SearchMobile(LocationSearchQuery query, bool? fullHistory, bool? includeManual, HttpContext context, TimeZoneInfo zone,
        IDataProtectionProvider protection, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var grant = await MobileDevices.Access(context, connection, tx);
        if (grant == null) return Results.Unauthorized();
        if (!grant.LocationHistoryAccess) return Results.StatusCode(403);
        var result = await Read(query, fullHistory == true, includeManual == true, zone, protection, connection, tx, ct);
        await tx.CommitAsync(ct);
        return Results.Ok(result);
    }

    static async Task<LocationSearchPage> Read(LocationSearchQuery query, bool fullHistory, bool includeManual, TimeZoneInfo zone,
        IDataProtectionProvider protection, NpgsqlConnection connection, NpgsqlTransaction tx, CancellationToken ct)
    {
        var term = query.Term?.Trim() ?? "";
        var near = query.Near;
        if (near != null && (term.Length > 0 || !double.IsFinite(near.Latitude) || !double.IsFinite(near.Longitude)
                || Math.Abs(near.Latitude) > 90 || Math.Abs(near.Longitude) > 180))
            throw new ArgumentException("Choose a valid map position without a name filter.");
        if (near is { Radius: < 100 or > 5_000 })
            throw new ArgumentException("Choose a search radius from 100 to 5000 meters.");
        if (query.SavedPlace is { } && (near != null || term.Length > 0 || query.SavedPlace == Guid.Empty))
            throw new ArgumentException("Choose one saved place without another search filter.");
        if (near == null && query.SavedPlace == null && (term.Length is < 1 or > 160 || term.Any(char.IsControl)))
            throw new ArgumentException("Enter a place name of up to 160 characters.");
        var from = query.From ?? new DateOnly(1970, 1, 1);
        var to = query.To ?? new DateOnly(9998, 12, 31);
        var (start, end) = RouteTracks.Bounds(from, to, zone);

        string? placeId = null;
        string scope;
        string purpose;
        if (query.SavedPlace is { } savedId)
        {
            var place = await LocationPlaceDirectory.Find(savedId, connection, tx, ct);
            near = place?.Center;
            placeId = place?.PlaceId;
            if (near == null && placeId == null) return new(zone.Id, [], null);
            scope = JsonSerializer.Serialize(new { savedId, near, placeId, from, to, zone.Id });
            purpose = "location-saved-place-v1";
        }
        else if (near != null)
        {
            scope = JsonSerializer.Serialize(new { near = near.Radius == LocationPlaceNames.RadiusMeters ? near with { RadiusMeters = null } : near,
                from, to, zone.Id });
            purpose = "location-nearby-v1";
        }
        else
        {
            scope = JsonSerializer.Serialize(new { term, from, to, zone.Id, query.IncludePhoneNames });
            purpose = "location-search-v1";
        }
        var protector = protection.CreateProtector(purpose, scope);
        var position = query.Cursor == null ? null : Decode(protector, query.Cursor, value => value.StartMs >= 0 &&
            (value.Id == null || IsVisitId(value.Id) || IsPhoneStopId(value.Id) ||
                LocationVisitNames.IsNameId(value.Id) || ManualLocationVisits.FocusId(value.Id) != null));
        // Older Android builds only render a continuation after a nonempty page.
        var legacyRange = query.From != null && query.To != null && to.DayNumber - from.DayNumber < LegacyPhoneSearchDays;
        var (phoneRows, searchedFrom) = near != null || (query.SavedPlace == null && query.IncludePhoneNames && (fullHistory || legacyRange))
            ? await PhoneVisits(term, near, start, end, position, near != null || fullHistory ? CandidateDaysPerPage : LegacyPhoneSearchDays,
                zone, connection, tx, ct)
            : (Array.Empty<Row>(), null as long?);
        var rows = near != null || placeId != null
            ? await LocationNearbyVisits.Read(near, placeId, start, end, position?.StartMs, position?.Id, searchedFrom, PageSize + 1, connection, tx, ct)
            : (await connection.QueryAsync<Row>(new CommandDefinition($"""
            WITH in_scope AS ({GoogleTimelineImport.ScopedRecords}), matches AS (
                SELECT g.id,coalesce(n.name,reused.name,g.place_name) AS name,
                    coalesce(n.arrival_ms,g.start_ms) AS start_ms,coalesce(n.departure_ms,g.end_ms) AS end_ms
                FROM in_scope g
                LEFT JOIN location_visit_names n ON n.google_id=g.id
                {GoogleNameReuse}
                WHERE g.kind='visit' AND (n.arrival_ms IS NULL OR {LocationVisitNames.CorrectedRange} && int8range(@start,@end,'[)'))
                UNION ALL
                SELECT 'named-'||replace(id::text,'-',''),name,coalesce(arrival_ms,start_ms),coalesce(departure_ms,end_ms)
                FROM location_visit_names WHERE @includePhoneNames AND point_id IS NOT NULL AND name IS NOT NULL
                    AND (CASE WHEN arrival_ms IS NULL THEN {LocationVisitNames.Range}
                        ELSE {LocationVisitNames.CorrectedRange} END) && int8range(@start,@end,'[)')
                UNION ALL
                SELECT 'manual-'||replace(id::text,'-',''),name,start_ms,end_ms
                FROM {ManualLocationVisits.Table} WHERE @includeManual AND {ManualLocationVisits.Range} && int8range(@start,@end,'[)')
            )
            SELECT id,name,start_ms AS StartMs,end_ms AS EndMs FROM matches
            WHERE strpos(lower(name),lower(@term)) > 0
                AND (CAST(@searchedFrom AS bigint) IS NULL OR start_ms>=@searchedFrom)
                AND (CAST(@beforeMs AS bigint) IS NULL OR start_ms<@beforeMs
                    OR (start_ms=@beforeMs AND id COLLATE "C"<@beforeId))
            ORDER BY start_ms DESC,id COLLATE "C" DESC LIMIT @limit
            """, new { term, start, end, beforeMs = position?.StartMs, beforeId = position?.Id,
                limit = PageSize + 1, query.IncludePhoneNames, includeManual, searchedFrom }, tx, cancellationToken: ct))).AsList();
        var matches = rows.Concat(phoneRows).OrderByDescending(row => row.StartMs).ThenByDescending(row => row.Id, StringComparer.Ordinal)
            .Take(PageSize).Select(row =>
        {
            return new LocationSearchMatch(row.Id, row.Name, DayAt(Math.Max(row.StartMs, start), zone), row.StartMs, row.EndMs);
        }).ToArray();
        var next = rows.Count + phoneRows.Length > PageSize ? new Position(matches[^1].StartMs, matches[^1].Id)
            : searchedFrom is { } boundary ? new Position(boundary, null) : null;
        return new(zone.Id, matches, next != null ? protector.Protect(JsonSerializer.Serialize(next)) : null);
    }

    internal static DateOnly DayAt(long at, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(at), zone).Date);

    static async Task<(Row[] Rows, long? SearchedFrom)> PhoneVisits(string term, LocationSearchCenter? near, long start, long end,
        Position? position, int dayLimit, TimeZoneInfo zone, NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct)
    {
        var upper = end;
        if (position != null)
        {
            var day = DayAt(Math.Max(position.StartMs, start), zone);
            // A result cursor can leave more visits on the same day. Keep its full trace for inference.
            upper = position.Id == null ? position.StartMs : RouteTracks.Bounds(day, day, zone).End;
        }
        if (upper <= start) return ([], null);
        var places = await LocationPlaceNames.Read(upper, c, tx, ct);
        if (places.Count > LocationPlaceNames.MaximumPlaces)
        {
            if (near == null) return ([], null);
            places = [];
        }
        var areas = near != null
            ? LocationPlaceNames.SearchAreas(near.Latitude, near.Longitude, near.Radius).Select(area => (Area: area, AfterMs: start)).ToArray()
            : places.Where(place => place.Latitude != null && place.Longitude != null &&
                place.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
            .SelectMany(place => LocationPlaceNames.SearchAreas(place.Latitude!.Value, place.Longitude!.Value, place.RadiusMeters)
                .Select(area => (Area: area, place.AfterMs)))
            .GroupBy(item => item.Area).Select(group => (Area: group.Key, AfterMs: group.Min(item => item.AfterMs))).ToArray();
        if (areas.Length == 0) return ([], null);

        var timezone = TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : zone.Id;
        var candidateDays = (await c.QueryAsync<long>(new CommandDefinition("""
            WITH areas AS (SELECT box(point(west,south),point(east,north)) AS bounds, active_ms
                FROM unnest(@west,@south,@east,@north,@active) AS boxes(west,south,east,north,active_ms)), candidate AS (
                SELECT p.observed_ms AS at_ms FROM areas a JOIN route_points p
                    ON point(p.longitude,p.latitude)<@a.bounds
                WHERE p.observed_ms>=greatest(@start,a.active_ms) AND p.observed_ms<@upper
                    AND NOT p.mock AND p.accuracy_meters BETWEEN 0 AND 50
                UNION ALL
                SELECT greatest(coalesce(n.arrival_ms,n.start_ms),@start) FROM location_visit_names n
                JOIN route_points p ON p.device_id=n.device_id AND p.id=n.point_id
                WHERE (@byPosition OR n.name IS NULL) AND (n.corrected_latitude IS NOT NULL OR n.arrival_ms IS NOT NULL)
                    AND coalesce(n.arrival_ms,n.start_ms)<@upper
                    AND greatest(coalesce(n.departure_ms,n.end_ms),coalesce(n.arrival_ms,n.start_ms)+1)>@start
                    AND EXISTS (SELECT FROM areas a WHERE coalesce(n.arrival_ms,n.start_ms)>=a.active_ms AND
                        point(coalesce(n.corrected_longitude,p.longitude),coalesce(n.corrected_latitude,p.latitude))<@a.bounds)
            )
            SELECT min(at_ms) FROM candidate GROUP BY (to_timestamp(at_ms/1000.0) AT TIME ZONE @timezone)::date
            ORDER BY min(at_ms) DESC LIMIT @limit
            """, new { start, upper, timezone, limit = dayLimit + 1, byPosition = near != null,
                west = areas.Select(item => item.Area.West).ToArray(), south = areas.Select(item => item.Area.South).ToArray(),
                east = areas.Select(item => item.Area.East).ToArray(), north = areas.Select(item => item.Area.North).ToArray(),
                active = areas.Select(item => item.AfterMs).ToArray() },
            tx, cancellationToken: ct))).Select(at => DayAt(at, zone)).Distinct().ToArray();
        var matches = new Dictionary<string, Row>();
        foreach (var day in candidateDays.Take(dayLimit))
        {
            foreach (var stop in await LocationTimeline.ReadPhoneStops(day, zone, places, c, tx, ct))
            {
                var name = stop.VisitName?.Name ?? stop.ReusedName;
                if (near == null ? stop.ReusedName?.Contains(term, StringComparison.OrdinalIgnoreCase) != true
                    : !LocationNearbyVisits.Contains(near, stop.VisitName?.Position ?? stop.Path[0])) continue;
                var at = stop.VisitName?.ArrivalMs ?? stop.StartMs;
                var until = stop.VisitName?.DepartureMs ?? stop.EndMs;
                var id = near != null ? stop.VisitName?.Id ?? stop.Id : stop.Id;
                if (at >= end || Math.Max(until, at + 1) <= start || DayAt(Math.Max(at, start), zone) != day) continue;
                if (position != null && (at > position.StartMs ||
                    (at == position.StartMs && StringComparer.Ordinal.Compare(id, position.Id) >= 0))) continue;
                matches.TryAdd(id, new(id, name, at, until));
            }
        }
        long? searchedFrom = null;
        if (candidateDays.Length > dayLimit)
        {
            var oldest = candidateDays[dayLimit - 1];
            searchedFrom = RouteTracks.Bounds(oldest, oldest, zone).Start;
        }
        return (matches.Values.ToArray(), searchedFrom);
    }

    internal static Position Decode(IDataProtector protector, string cursor, Func<Position, bool> valid)
    {
        if (cursor.Length is > 0 and <= 4096)
        {
            try
            {
                var position = JsonSerializer.Deserialize<Position>(protector.Unprotect(cursor));
                if (position != null && valid(position))
                    return position;
            }
            catch (CryptographicException) { }
            catch (JsonException) { }
        }
        throw new ArgumentException("Invalid cursor for this location search.");
    }

    internal static bool IsVisitId(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
    internal static bool IsPhoneStopId(string? value) => value is { Length: 70 } && value.StartsWith("stop-", StringComparison.Ordinal)
        && value[37] == '-' && Guid.TryParseExact(value.AsSpan(5, 32), "N", out _) && Guid.TryParseExact(value.AsSpan(38), "N", out _);
}
