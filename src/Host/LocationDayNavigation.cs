using Dapper;
using Npgsql;

namespace Life;

internal sealed record LocationDayNavigation(DateOnly? Previous, DateOnly? Next)
{
    const string GoogleEnd = "greatest(g.end_ms,g.start_ms+1)";
    const string OriginalGoogleTime = """
        NOT EXISTS (SELECT FROM location_visit_names n WHERE n.google_id=g.id AND n.arrival_ms IS NOT NULL)
        """;

    internal static async Task<LocationDayNavigation> Read(long start, long end, TimeZoneInfo zone,
        NpgsqlConnection connection, NpgsqlTransaction tx, CancellationToken ct)
    {
        // A span covering a boundary provides the nearest possible instant. Otherwise seek to the next start or previous end.
        var (previous, next) = await connection.QuerySingleAsync<(long?, long?)>(new CommandDefinition($"""
            WITH candidates(previous_ms,next_ms) AS (
                SELECT (SELECT observed_ms FROM route_points WHERE observed_ms<@start AND NOT mock
                            ORDER BY observed_ms DESC LIMIT 1),
                       (SELECT observed_ms FROM route_points WHERE observed_ms>=@end AND NOT mock
                            ORDER BY observed_ms LIMIT 1)
                UNION ALL
                SELECT CASE WHEN EXISTS (SELECT FROM google_timeline_records g
                             WHERE {GoogleTimelineImport.Range} @> (@start::bigint-1) AND {OriginalGoogleTime})
                            THEN @start-1 ELSE (SELECT {GoogleEnd}-1 FROM google_timeline_records g
                             WHERE {GoogleEnd}<=@start AND {OriginalGoogleTime} ORDER BY {GoogleEnd} DESC LIMIT 1) END,
                       CASE WHEN EXISTS (SELECT FROM google_timeline_records g
                             WHERE {GoogleTimelineImport.Range} @> @end::bigint AND {OriginalGoogleTime})
                            THEN @end ELSE (SELECT g.start_ms FROM google_timeline_records g
                             WHERE g.start_ms>=@end AND {OriginalGoogleTime} ORDER BY g.start_ms LIMIT 1) END
                UNION ALL
                SELECT max(least(upper(span),@start)-1) FILTER (WHERE lower(span)<@start),
                       min(greatest(lower(span),@end)) FILTER (WHERE upper(span)>@end)
                FROM (
                    SELECT {ManualLocationVisits.Range} AS span FROM {ManualLocationVisits.Table}
                    UNION ALL
                    SELECT {ManualLocationTrips.Range} FROM {ManualLocationTrips.Table}
                    UNION ALL
                    SELECT CASE WHEN arrival_ms IS NULL THEN {LocationVisitNames.Range}
                                ELSE {LocationVisitNames.CorrectedRange} END
                    FROM location_visit_names WHERE arrival_ms IS NOT NULL OR
                        (point_id IS NOT NULL AND (name IS NOT NULL OR corrected_latitude IS NOT NULL))
                ) visible_intervals
            )
            SELECT max(previous_ms),min(next_ms) FROM candidates
            """, new { start, end }, tx, cancellationToken: ct));
        return new(DateAt(previous, zone), DateAt(next, zone));
    }

    static DateOnly? DateAt(long? ms, TimeZoneInfo zone)
    {
        if (ms == null) return null;
        var date = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ms.Value), zone).Date;
        return date.Year is >= 1970 and <= 9998 ? DateOnly.FromDateTime(date) : null;
    }
}
