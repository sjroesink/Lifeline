using System.Data;
using Dapper;
using Npgsql;

namespace Life;

internal sealed record LocationCalendarMonth(DateOnly Month, string Zone, IReadOnlyList<LocationCalendarDay> Days);
internal sealed record LocationCalendarDay(int Day, bool Google, bool Phone, bool Erased, bool Manual);
internal sealed record LocationHourPresence(long StartMs, long EndMs, bool Google, bool Phone, bool Erased, bool Manual);

internal static class LocationCalendar
{
    const string Path = "/location-history/month";

    internal static void Map(RouteGroupBuilder owner) => owner.MapGet(Path, Owner).Produces(400);

    internal static void MapMobile(RouteGroupBuilder mobile) => mobile.MapGet(Path, Mobile).ExcludeFromDescription();

    static async Task<LocationCalendarMonth> Owner(DateOnly month, TimeZoneInfo zone, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        return await Read(month, zone, connection, null, ct);
    }

    static async Task<IResult> Mobile(DateOnly month, TimeZoneInfo zone, HttpContext context, NpgsqlDataSource db,
        CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var grant = await MobileDevices.Access(context, connection, tx);
        if (grant == null) return Results.Unauthorized();
        if (!grant.LocationHistoryAccess) return Results.StatusCode(403);
        var report = await Read(month, zone, connection, tx, ct);
        await tx.CommitAsync(ct);
        return Results.Ok(report);
    }

    static async Task<LocationCalendarMonth> Read(DateOnly month, TimeZoneInfo zone, NpgsqlConnection connection,
        NpgsqlTransaction? tx, CancellationToken ct)
    {
        if (month.Day != 1 || month.Year is < 1970 or > 9998)
            throw new ArgumentException("Choose the first day of a month from 1970 through 9998.");

        var bounds = Enumerable.Range(0, DateTime.DaysInMonth(month.Year, month.Month))
            .Select(offset =>
            {
                var day = month.AddDays(offset);
                return RouteTracks.Bounds(day, day, zone);
            }).ToArray();
        var days = await ReadWindows(bounds, connection, tx, ct);
        return new(month, zone.Id, days.Select((row, i) =>
            new LocationCalendarDay(i + 1, row.Google, row.Phone, row.Erased, row.Manual)).ToArray());
    }

    internal static async Task<IReadOnlyList<LocationHourPresence>> ReadHours(long start, long end,
        NpgsqlConnection connection, NpgsqlTransaction tx, CancellationToken ct)
    {
        const long hourMs = 3_600_000;
        var bounds = new List<(long Start, long End)>();
        for (long cursor = start; cursor < end; cursor += hourMs)
            bounds.Add((cursor, Math.Min(cursor + hourMs, end)));
        return await ReadWindows(bounds, connection, tx, ct);
    }

    internal static async Task<IReadOnlyList<LocationHourPresence>> ReadWindows(
        IReadOnlyList<(long Start, long End)> bounds, NpgsqlConnection connection, NpgsqlTransaction? tx, CancellationToken ct,
        bool includeTripCorrections = false)
    {
        var windows = await connection.QueryAsync<LocationHourPresence>(new CommandDefinition($"""
            SELECT d.start_ms AS StartMs, d.end_ms AS EndMs,
                (EXISTS (SELECT FROM google_timeline_records g
                    WHERE {GoogleTimelineImport.Range} && int8range(d.start_ms,d.end_ms,'[)')
                        AND NOT EXISTS (SELECT FROM location_visit_names n
                            WHERE n.google_id=g.id AND n.arrival_ms IS NOT NULL))
                    OR EXISTS (SELECT FROM location_visit_names
                        WHERE google_id IS NOT NULL AND arrival_ms IS NOT NULL
                            AND {LocationVisitNames.CorrectedRange} && int8range(d.start_ms,d.end_ms,'[)'))) AS Google,
                (EXISTS (SELECT FROM route_points
                    WHERE observed_ms>=d.start_ms AND observed_ms<d.end_ms AND NOT mock)
                    OR EXISTS (SELECT FROM location_visit_names
                        WHERE point_id IS NOT NULL AND (
                            (arrival_ms IS NOT NULL AND {LocationVisitNames.CorrectedRange} && int8range(d.start_ms,d.end_ms,'[)'))
                            OR (arrival_ms IS NULL AND (name IS NOT NULL OR corrected_latitude IS NOT NULL)
                                AND {LocationVisitNames.Range} && int8range(d.start_ms,d.end_ms,'[)'))))
                    OR (@includeTripCorrections AND EXISTS (SELECT FROM {LocationTripModes.Table}
                        WHERE point_id IS NOT NULL AND mode IS NOT NULL
                            AND {LocationVisitNames.Range} && int8range(d.start_ms,d.end_ms,'[)')))) AS Phone,
                EXISTS (SELECT FROM erased_route_periods e
                    WHERE e.start_ms<d.end_ms AND e.end_ms>d.start_ms AND d.start_ms<d.end_ms) AS Erased,
                (EXISTS (SELECT FROM {ManualLocationVisits.Table}
                    WHERE {ManualLocationVisits.Range} && int8range(d.start_ms,d.end_ms,'[)'))
                OR EXISTS (SELECT FROM {ManualLocationTrips.Table}
                    WHERE {ManualLocationTrips.Range} && int8range(d.start_ms,d.end_ms,'[)'))) AS Manual
            FROM unnest(@starts,@ends) WITH ORDINALITY AS d(start_ms,end_ms,window_index)
            ORDER BY d.window_index
            """, new { starts = bounds.Select(item => item.Start).ToArray(), ends = bounds.Select(item => item.End).ToArray(),
                includeTripCorrections },
            tx, cancellationToken: ct));
        return windows.AsList();
    }
}
