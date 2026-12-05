using Dapper;
using Npgsql;

namespace Life;

internal static class LocationNearbyVisits
{
    internal static bool Contains(LocationSearchCenter center, ActivityCoordinate position) =>
        LocationPlaceNames.Distance(center.Latitude, center.Longitude, position.Latitude, position.Longitude)
            <= center.Radius;

    internal static async Task<List<LocationSearch.Row>> Read(LocationSearchCenter? center, string? placeId, long start, long end,
        long? beforeMs, string? beforeId, long? searchedFrom, int limit, NpgsqlConnection connection, NpgsqlTransaction tx,
        CancellationToken ct)
    {
        var areas = center == null ? [] : LocationPlaceNames.SearchAreas(center.Latitude, center.Longitude, center.Radius).ToArray();
        // Boxes make the primary search indexable. Apply the spherical radius after resolving corrected positions.
        var threshold = Math.Pow(Math.Sin((center?.Radius ?? 0) / (2 * LocationPlaceNames.EarthRadiusMeters)), 2);
        return (await connection.QueryAsync<LocationSearch.Row>(new CommandDefinition($"""
            WITH areas AS (SELECT box(point(west,south),point(east,north)) AS bounds
                FROM unnest(@west,@south,@east,@north) AS boxes(west,south,east,north)), google_ids AS (
                SELECT g.id FROM areas a JOIN google_timeline_records g
                    ON point(g.longitude,g.latitude)<@a.bounds
                WHERE g.kind='visit' AND g.latitude IS NOT NULL
                UNION
                SELECT n.google_id FROM location_visit_names n
                WHERE n.google_id IS NOT NULL AND n.corrected_latitude IS NOT NULL AND EXISTS (SELECT FROM areas a
                    WHERE point(n.corrected_longitude,n.corrected_latitude)<@a.bounds)
                UNION
                SELECT id FROM google_timeline_records WHERE kind='visit' AND place_id=@placeId
            ), matches AS (
                SELECT g.id,coalesce(n.name,reused.name,g.place_name) AS name,
                    coalesce(n.arrival_ms,g.start_ms) AS start_ms,coalesce(n.departure_ms,g.end_ms) AS end_ms,
                    coalesce(n.corrected_latitude,g.latitude) AS latitude,coalesce(n.corrected_longitude,g.longitude) AS longitude,
                    nullif(g.place_id,'') AS place_id
                FROM google_ids i JOIN google_timeline_records g ON g.id=i.id
                LEFT JOIN location_visit_names n ON n.google_id=g.id
                {LocationSearch.GoogleNameReuse}
                UNION ALL
                SELECT 'manual-'||replace(m.id::text,'-',''),m.name,m.start_ms,m.end_ms,m.latitude,m.longitude,NULL
                FROM areas a JOIN {ManualLocationVisits.Table} m ON point(m.longitude,m.latitude)<@a.bounds
            )
            SELECT id,name,start_ms AS StartMs,end_ms AS EndMs FROM matches
            WHERE start_ms<@end AND greatest(end_ms,start_ms+1)>@start
                AND (CAST(@searchedFrom AS bigint) IS NULL OR start_ms>=@searchedFrom)
                AND (CAST(@beforeMs AS bigint) IS NULL OR start_ms<@beforeMs
                    OR (start_ms=@beforeMs AND id COLLATE "C"<@beforeId))
                AND (place_id=@placeId OR ((@placeId::text IS NULL OR place_id IS NULL)
                    AND power(sin(radians(latitude-@latitude)/2),2)
                    + cos(radians(latitude))*cos(radians(@latitude))*power(sin(radians(longitude-@longitude)/2),2) <= @threshold))
            ORDER BY start_ms DESC,id COLLATE "C" DESC LIMIT @limit
            """, new { start, end, beforeMs, beforeId, searchedFrom, limit, placeId,
                latitude = center?.Latitude, longitude = center?.Longitude, threshold,
                west = areas.Select(area => area.West).ToArray(), south = areas.Select(area => area.South).ToArray(),
                east = areas.Select(area => area.East).ToArray(), north = areas.Select(area => area.North).ToArray() },
            tx, cancellationToken: ct))).AsList();
    }
}
