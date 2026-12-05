using System.Data;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Life;

internal sealed record TripSearchQuery(string? Term = null, DateOnly? From = null, DateOnly? To = null,
    string? Mode = null, string? Source = null, string? Cursor = null);
internal sealed record TripSearchMatch(string Id, string? Name, DateOnly Day, long StartMs, long EndMs,
    string Source, string Mode, bool ModeCorrected);
internal sealed record TripSearchPage(string Zone, IReadOnlyList<TripSearchMatch> Trips, string? NextCursor, bool Truncated);

internal static class LocationTripSearch
{
    const string Path = "/location-history/trips/search";
    const int PageSize = 25;
    const int PhoneDaysPerPage = 12;

    sealed record Row(string Id, string? Name, long StartMs, long EndMs, long SortMs, string Source, string Mode, bool ModeCorrected);

    internal static bool IsPhoneTripId(string? value) => value is { Length: 70 } && value.StartsWith("trip-", StringComparison.Ordinal)
        && value[37] == '-' && Guid.TryParseExact(value.AsSpan(5, 32), "N", out _) && Guid.TryParseExact(value.AsSpan(38), "N", out _);

    internal static void Map(RouteGroupBuilder owner) =>
        owner.MapPost(Path, Search).WithMetadata(new RequestSizeLimitAttribute(8192)).Produces<TripSearchPage>().Produces(400);

    internal static void MapMobile(RouteGroupBuilder mobile) =>
        mobile.MapPost(Path, SearchMobile).WithMetadata(new RequestSizeLimitAttribute(8192)).ExcludeFromDescription();

    static Task<IResult> Search(TripSearchQuery query, TimeZoneInfo zone, IDataProtectionProvider protection,
        NpgsqlDataSource db, CancellationToken ct) => Run(query, zone, protection, db, null, ct);

    static Task<IResult> SearchMobile(TripSearchQuery query, HttpContext phone, TimeZoneInfo zone, IDataProtectionProvider protection,
        NpgsqlDataSource db, CancellationToken ct) => Run(query, zone, protection, db, phone, ct);

    static async Task<IResult> Run(TripSearchQuery query, TimeZoneInfo zone, IDataProtectionProvider protection,
        NpgsqlDataSource db, HttpContext? phone, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        if (phone != null)
        {
            var grant = await MobileDevices.Access(phone, connection, tx);
            if (grant == null) return Results.Unauthorized();
            if (!grant.LocationHistoryAccess) return Results.StatusCode(403);
        }
        var result = await Read(query, zone, protection, connection, tx, ct);
        await tx.CommitAsync(ct);
        return Results.Ok(result);
    }

    static async Task<TripSearchPage> Read(TripSearchQuery query, TimeZoneInfo zone, IDataProtectionProvider protection,
        NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct)
    {
        var term = query.Term?.Trim() ?? "";
        var mode = query.Mode;
        var source = query.Source;
        if (term.Length > 160 || term.Any(char.IsControl) || source is not (null or "google" or "phone" or "manual") ||
            (mode is not (null or "VEHICLE" or "MIXED") && !LocationTripModes.IsSupported(mode)))
            throw new ArgumentException("Provide a valid trip name, source and travel mode.");
        if (term.Length > 0 && source is not (null or "manual"))
            throw new ArgumentException("Only a manual trip has a searchable name.");
        var from = query.From ?? new DateOnly(1970, 1, 1);
        var to = query.To ?? new DateOnly(9998, 12, 31);
        var (start, end) = RouteTracks.Bounds(from, to, zone);
        var scope = JsonSerializer.Serialize(new { term, from, to, mode, source, zone.Id });
        var protector = protection.CreateProtector("location-trip-search-v1", scope);
        var position = query.Cursor == null ? null : LocationSearch.Decode(protector, query.Cursor, value =>
            value.StartMs >= start && value.StartMs < end &&
            (value.Id == null || LocationSearch.IsVisitId(value.Id) || ManualLocationTrips.FocusId(value.Id) != null ||
                IsPhoneTripId(value.Id) || LocationTripModes.IsCorrectionId(value.Id)));
        var lookupPhone = term.Length == 0 && source is (null or "phone");
        var (phone, searchedFrom, truncated) = lookupPhone
            ? await PhoneRows(mode, start, end, position, zone, c, tx, ct)
            : (Array.Empty<Row>(), null as long?, false);

        var stored = source == "phone" ? [] : (await c.QueryAsync<Row>(new CommandDefinition($"""
            WITH candidates AS (
                SELECT g.id,NULL::text AS name,g.start_ms,g.end_ms,'google' AS source,
                    coalesce(m.mode,CASE
                        WHEN g.category='ON_FOOT' THEN 'WALKING'
                        WHEN g.category='IN_VEHICLE' THEN 'VEHICLE'
                        WHEN g.category IN ('WALKING','RUNNING','CYCLING','IN_PASSENGER_VEHICLE','IN_BUS','IN_TRAIN',
                            'IN_SUBWAY','IN_TRAM','IN_FERRY','FLYING') THEN g.category ELSE 'UNKNOWN' END) AS mode,
                    m.mode IS NOT NULL AS mode_corrected
                FROM google_timeline_records g LEFT JOIN {LocationTripModes.Table} m ON m.google_id=g.id
                WHERE @includeGoogle AND g.kind='trip'
                    AND int8range(g.start_ms,greatest(g.end_ms,g.start_ms+1),'[)') && int8range(@start,@end,'[)')
                UNION ALL
                SELECT 'manual-trip-'||replace(id::text,'-',''),name,start_ms,end_ms,'manual',coalesce(mode,'UNKNOWN'),false
                FROM {ManualLocationTrips.Table}
                WHERE @includeManual AND {ManualLocationTrips.Range} && int8range(@start,@end,'[)')
                    AND (@term='' OR strpos(lower(name),lower(@term)) > 0)
            )
            SELECT id,name,start_ms AS StartMs,end_ms AS EndMs,greatest(start_ms,@start) AS SortMs,
                source,mode,mode_corrected AS ModeCorrected
            FROM candidates
            WHERE (CAST(@mode AS text) IS NULL OR mode=@mode)
                AND (CAST(@searchedFrom AS bigint) IS NULL OR greatest(start_ms,@start)>=@searchedFrom)
                AND (CAST(@beforeMs AS bigint) IS NULL OR greatest(start_ms,@start)<@beforeMs
                    OR (greatest(start_ms,@start)=@beforeMs AND id COLLATE "C"<@beforeId))
            ORDER BY SortMs DESC,id COLLATE "C" DESC LIMIT @limit
            """, new { term, mode, start, end, searchedFrom, beforeMs = position?.StartMs, beforeId = position?.Id,
                includeManual = source != "google", includeGoogle = term.Length == 0 && source != "manual", limit = PageSize + 1 },
            tx, cancellationToken: ct))).AsList();

        var matches = stored.Concat(phone).OrderByDescending(row => row.SortMs).ThenByDescending(row => row.Id, StringComparer.Ordinal)
            .Take(PageSize).ToArray();
        var next = stored.Count + phone.Length > PageSize
            ? new LocationSearch.Position(matches[^1].SortMs, matches[^1].Id)
            : searchedFrom is { } boundary ? new LocationSearch.Position(boundary, null) : null;
        return new(zone.Id, matches.Select(row => new TripSearchMatch(row.Id, row.Name, LocationSearch.DayAt(row.SortMs, zone),
            row.StartMs, row.EndMs, row.Source, row.Mode, row.ModeCorrected)).ToArray(),
            next == null ? null : protector.Protect(JsonSerializer.Serialize(next)), truncated);
    }

    static async Task<(Row[] Rows, long? SearchedFrom, bool Truncated)> PhoneRows(string? mode, long start, long end,
        LocationSearch.Position? position, TimeZoneInfo zone, NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct)
    {
        var upper = end;
        if (position != null)
        {
            // A result cursor can leave more trips on its day. Keep that day's full trace for inference.
            var focusDay = LocationSearch.DayAt(position.StartMs, zone);
            upper = position.Id == null ? position.StartMs : RouteTracks.Bounds(focusDay, focusDay, zone).End;
        }
        var rows = new Dictionary<string, Row>();
        var truncated = false;
        for (var index = 0; index <= PhoneDaysPerPage && upper > start; index++)
        {
            // Seek directly to the latest candidate instant so days without data need no separate query.
            var latest = await c.ExecuteScalarAsync<long?>(new CommandDefinition($"""
                SELECT greatest(
                    (SELECT observed_ms FROM route_points WHERE observed_ms>=@start AND observed_ms<@upper
                        AND NOT mock AND accuracy_meters BETWEEN 0 AND 50 ORDER BY observed_ms DESC LIMIT 1),
                    (SELECT max(least(greatest(end_ms,start_ms+1),@upper)-1) FROM location_trip_modes
                        WHERE point_id IS NOT NULL AND mode IS NOT NULL AND {LocationVisitNames.Range} && int8range(@start,@upper,'[)')))
                """, new { start, upper }, tx, cancellationToken: ct));
            if (latest == null) break;
            if (index == PhoneDaysPerPage) return (rows.Values.ToArray(), upper, truncated);
            var day = LocationSearch.DayAt(latest.Value, zone);
            upper = RouteTracks.Bounds(day, day, zone).Start;
            var (trips, limited) = await LocationTimeline.ReadPhoneTrips(day, zone, c, tx, ct);
            truncated |= limited;
            foreach (var trip in trips)
            {
                var sort = Math.Max(trip.StartMs, start);
                var shownMode = trip.TripMode?.Mode ?? trip.TravelEstimate?.Mode ?? (trip.TravelEstimate?.Mixed == true ? "MIXED" : "UNKNOWN");
                if ((mode != null && mode != shownMode) || sort >= end || Math.Max(trip.EndMs, trip.StartMs + 1) <= start ||
                    LocationSearch.DayAt(sort, zone) != day) continue;
                if (position != null && (sort > position.StartMs ||
                    (sort == position.StartMs && StringComparer.Ordinal.Compare(trip.Id, position.Id) >= 0))) continue;
                rows.TryAdd(trip.Id, new(trip.Id, null, trip.StartMs, trip.EndMs, sort, "phone", shownMode, trip.TripMode?.Mode != null));
            }
        }
        return (rows.Values.ToArray(), null, truncated);
    }
}
