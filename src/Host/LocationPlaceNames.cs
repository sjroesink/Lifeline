using Dapper;
using Npgsql;

namespace Life;

internal sealed record ReusablePlaceName(string Name, long AfterMs, string? PlaceId, double? Latitude, double? Longitude, int RadiusMeters);
internal readonly record struct PlaceSearchArea(double West, double South, double East, double North);

internal static class LocationPlaceNames
{
    internal const int RadiusMeters = 100;
    internal const int MinimumRadiusMeters = 25;
    internal const int MaximumRadiusMeters = 5_000;
    internal const double EarthRadiusMeters = 6_371_000;
    internal const int MaximumPlaces = 1000;

    internal static async Task<IReadOnlyList<ReusablePlaceName>> Read(long end,
        NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct) =>
        (await c.QueryAsync<ReusablePlaceName>(new CommandDefinition("""
            SELECT n.name,coalesce(n.departure_ms,n.end_ms) AS AfterMs,g.place_id AS PlaceId,
                coalesce(n.corrected_latitude,g.latitude,p.latitude) AS Latitude,
                coalesce(n.corrected_longitude,g.longitude,p.longitude) AS Longitude,
                n.reuse_radius_meters AS RadiusMeters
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
        return Resolve(places, start, (lat, lon, radius) =>
        {
            var inside = true;
            var intersects = false;
            for (var i = first; i <= last; i++)
            {
                var point = points[i];
                var distance = Distance(lat, lon, point.Latitude, point.Longitude);
                var accuracy = point.AccuracyMeters!.Value;
                inside &= distance + accuracy <= radius;
                intersects |= distance - accuracy <= radius;
            }
            return (inside, intersects);
        });
    }

    internal static string? Pinned(VisitName annotation, long originalStart, IReadOnlyList<ReusablePlaceName> places) =>
        annotation is { Name: null, Position: { } pin }
            ? Resolve(places, annotation.ArrivalMs ?? originalStart, (lat, lon, radius) =>
            {
                var inside = Distance(lat, lon, pin.Latitude, pin.Longitude) <= radius;
                return (inside, inside);
            })
            : null;

    static string? Resolve(IReadOnlyList<ReusablePlaceName> places, long start,
        Func<double, double, int, (bool Inside, bool Intersects)> evidence)
    {
        string? match = null;
        string? possible = null;
        foreach (var place in places)
        {
            if (place.Latitude is not { } lat || place.Longitude is not { } lon || start < place.AfterMs)
                continue;
            var (inside, intersects) = evidence(lat, lon, place.RadiusMeters);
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

    internal static IEnumerable<PlaceSearchArea> SearchAreas(double lat, double lon, int radiusMeters = RadiusMeters)
    {
        // Use an enclosing spherical box; the stop still has to pass the exact distance and accuracy checks.
        const double radians = Math.PI / 180;
        var angle = (radiusMeters + 1) / EarthRadiusMeters;
        var south = Math.Max(-90, lat - angle / radians);
        var north = Math.Min(90, lat + angle / radians);
        if (south == -90 || north == 90)
        {
            yield return new(-180, south, 180, north);
            yield break;
        }
        var delta = Math.Asin(Math.Sin(angle) / Math.Cos(lat * radians)) / radians;
        var west = lon - delta;
        var east = lon + delta;
        yield return new(Math.Max(-180, west), south, Math.Min(180, east), north);
        if (west < -180) yield return new(west + 360, south, 180, north);
        if (east > 180) yield return new(-180, south, east - 360, north);
    }

    internal static double Distance(double lat1, double lon1, double lat2, double lon2)
    {
        const double radians = Math.PI / 180;
        var latitude = Math.Sin((lat2 - lat1) * radians / 2);
        var longitude = Math.Sin((lon2 - lon1) * radians / 2);
        var a = latitude * latitude + longitude * longitude *
            Math.Cos(lat1 * radians) * Math.Cos(lat2 * radians);
        return 2 * EarthRadiusMeters * Math.Asin(Math.Sqrt(Math.Clamp(a, 0, 1)));
    }
}
