using Dapper;
using Npgsql;

namespace Life;

internal sealed record ReusablePlaceName(string Name, long AfterMs, string? PlaceId, double? Latitude, double? Longitude);

internal static class LocationPlaceNames
{
    const double RadiusMeters = 100;
    internal const int MaximumPlaces = 1000;

    internal static async Task<IReadOnlyList<ReusablePlaceName>> Read(long end,
        NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct) =>
        (await c.QueryAsync<ReusablePlaceName>(new CommandDefinition("""
            SELECT n.name,coalesce(n.departure_ms,n.end_ms) AS AfterMs,g.place_id AS PlaceId,
                coalesce(n.corrected_latitude,g.latitude,p.latitude) AS Latitude,
                coalesce(n.corrected_longitude,g.longitude,p.longitude) AS Longitude
            FROM location_visit_names n
            LEFT JOIN google_timeline_records g ON g.id=n.google_id
            LEFT JOIN route_points p ON p.device_id=n.device_id AND p.id=n.point_id
            WHERE n.reuse_name AND coalesce(n.departure_ms,n.end_ms)<@end
            ORDER BY coalesce(n.departure_ms,n.end_ms) DESC,n.id LIMIT @limit
            """, new { end, limit = MaximumPlaces + 1 }, tx, cancellationToken: ct))).AsList();

    internal static string? Imported(GoogleTimelineRecord row, IReadOnlyList<ReusablePlaceName> places)
    {
        if (row.Kind != "visit" || row.VisitName?.Name != null || string.IsNullOrEmpty(row.PlaceId))
            return null;
        var start = row.VisitName?.ArrivalMs ?? row.StartMs;
        string? match = null;
        foreach (var place in places)
        {
            if (place.PlaceId != row.PlaceId || start < place.AfterMs)
                continue;
            if (match != null && match != place.Name)
                return null;
            match = place.Name;
        }
        return match;
    }

    internal static string? Observed(List<PhoneLocationPoint> points, int first, int last, VisitName? annotation,
        IReadOnlyList<ReusablePlaceName> places)
    {
        if (annotation?.Name != null)
            return null;
        if (annotation?.Position != null)
            return Pinned(annotation, points[first].ObservedAt, places);
        var start = annotation?.ArrivalMs ?? points[first].ObservedAt;
        return Resolve(places, start, (lat, lon) =>
        {
            var inside = true;
            var intersects = false;
            for (var i = first; i <= last; i++)
            {
                var point = points[i];
                var distance = Distance(lat, lon, point.Latitude, point.Longitude);
                var accuracy = point.AccuracyMeters!.Value;
                inside &= distance + accuracy <= RadiusMeters;
                intersects |= distance - accuracy <= RadiusMeters;
            }
            return (inside, intersects);
        });
    }

    internal static string? Pinned(VisitName annotation, long originalStart, IReadOnlyList<ReusablePlaceName> places) =>
        annotation is { Name: null, Position: { } pin }
            ? Resolve(places, annotation.ArrivalMs ?? originalStart, (lat, lon) =>
            {
                var inside = Distance(lat, lon, pin.Latitude, pin.Longitude) <= RadiusMeters;
                return (inside, inside);
            })
            : null;

    static string? Resolve(IReadOnlyList<ReusablePlaceName> places, long start, Func<double, double, (bool Inside, bool Intersects)> evidence)
    {
        string? match = null;
        string? possible = null;
        foreach (var place in places)
        {
            if (place.Latitude is not { } lat || place.Longitude is not { } lon || start < place.AfterMs)
                continue;
            var (inside, intersects) = evidence(lat, lon);
            if (!intersects)
                continue;
            if (possible != null && possible != place.Name)
                return null;
            possible = place.Name;
            if (inside)
                match = place.Name;
        }
        return match;
    }

    internal static double Distance(double lat1, double lon1, double lat2, double lon2)
    {
        const double radians = Math.PI / 180;
        var latitude = Math.Sin((lat2 - lat1) * radians / 2);
        var longitude = Math.Sin((lon2 - lon1) * radians / 2);
        var a = latitude * latitude + longitude * longitude *
            Math.Cos(lat1 * radians) * Math.Cos(lat2 * radians);
        return 12_742_000 * Math.Asin(Math.Sqrt(Math.Clamp(a, 0, 1)));
    }
}
