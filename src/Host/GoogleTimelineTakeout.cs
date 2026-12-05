using System.Text.Json;
using static Life.GoogleTimelineJson;

namespace Life;

internal static class GoogleTimelineTakeout
{
    internal static TimelineLocation? ReadLocation(JsonElement row)
    {
        if (Time(row, "timestamp", "timestampMs") is not { } at || Coordinates(row) is not { } point)
            return null;
        return new(at, point, Number(Property(row, "accuracy"), 0), String(Property(row, "source")),
            Number(Property(row, "altitude")), Number(Property(row, "velocity"), 0));
    }

    internal static IEnumerable<TimelineSegment> ReadObject(JsonElement row)
    {
        var visit = Property(row, "placeVisit");
        var activity = Property(row, "activitySegment");
        if (visit.ValueKind != JsonValueKind.Undefined)
        {
            foreach (var segment in ReadVisits(visit)) yield return segment;
        }
        if (activity.ValueKind != JsonValueKind.Undefined) yield return ReadTrip(activity);
        if (visit.ValueKind == JsonValueKind.Undefined && activity.ValueKind == JsonValueKind.Undefined)
            yield return new(null, null, [], 1);
    }

    static IEnumerable<TimelineSegment> ReadVisits(JsonElement value)
    {
        if (Duration(value) is { } time)
        {
            var location = Property(value, "location");
            var coordinate = Coordinates(location) ?? Coordinates(value, "centerLatE7", "centerLngE7");
            var visit = new TimelineVisit(time.Start, time.End, coordinate, String(Property(location, "placeId")),
                String(Property(location, "name")) ?? String(Property(location, "address")),
                String(Property(location, "semanticType")), Number(Property(value, "visitConfidence"), 0, 100) / 100);
            var (path, skipped) = ReadTimedPath(value);
            yield return new(visit, null, path, skipped);
        }
        else yield return new(null, null, [], 1);

        var children = Property(value, "childVisits");
        if (children.ValueKind != JsonValueKind.Array) yield break;
        foreach (var child in children.EnumerateArray())
            foreach (var segment in ReadVisits(child)) yield return segment;
    }

    static TimelineSegment ReadTrip(JsonElement value)
    {
        if (Duration(value) is not { } time) return new(null, null, [], 1);
        var origin = Coordinates(Property(value, "startLocation"));
        var destination = Coordinates(Property(value, "endLocation"));
        var mode = String(Property(value, "activityType"));
        var candidates = Property(value, "activities");
        double? probability = null;
        if (mode != null && candidates.ValueKind == JsonValueKind.Array)
            foreach (var candidate in candidates.EnumerateArray())
                if (String(Property(candidate, "activityType")) == mode)
                {
                    probability = Number(Property(candidate, "probability"), 0, 100) / 100;
                    break;
                }

        var (path, skipped) = ReadTimedPath(value);
        var waypointPath = Property(value, "waypointPath");
        var waypoints = Property(waypointPath, "waypoints");
        TimelineRouteEvidence? evidence = null;
        if (waypoints.ValueKind == JsonValueKind.Array)
        {
            var vertices = new List<TimelineRouteVertex>();
            var gap = true;
            foreach (var waypoint in waypoints.EnumerateArray())
            {
                if (Coordinates(waypoint) is { } position)
                {
                    vertices.Add(new(position, gap));
                    gap = false;
                }
                else
                {
                    skipped++;
                    gap = true;
                }
            }
            if (vertices.Count > 0) evidence = new(String(Property(waypointPath, "source")), vertices);
        }
        var trip = new TimelineTrip(time.Start, time.End, origin, destination, mode,
            Number(Property(value, "distance"), 0), probability, evidence);
        return new(null, trip, path, skipped);
    }

    static (IReadOnlyList<TimelinePathPoint> Points, int Skipped) ReadTimedPath(JsonElement interval)
    {
        var points = Property(Property(interval, "simplifiedRawPath"), "points");
        var path = new List<TimelinePathPoint>();
        if (points.ValueKind != JsonValueKind.Array) return (path, 0);
        var pendingGap = true;
        var skipped = 0;
        DateTimeOffset? previous = null;
        foreach (var row in points.EnumerateArray())
        {
            if (Time(row, "timestamp", "timestampMs") is not { } at || Coordinates(row) is not { } point)
            {
                skipped++;
                pendingGap = true;
                continue;
            }
            path.Add(new(new(at, point, Number(Property(row, "accuracyMeters"), 0)), pendingGap || at <= previous));
            pendingGap = false;
            previous = at;
        }
        return (path, skipped);
    }

    static (DateTimeOffset Start, DateTimeOffset End)? Duration(JsonElement row)
    {
        var duration = Property(row, "duration");
        return Time(duration, "startTimestamp", "startTimestampMs") is { } start &&
            Time(duration, "endTimestamp", "endTimestampMs") is { } end && end >= start ? (start, end) : null;
    }

    static DateTimeOffset? Time(JsonElement row, string iso, string milliseconds) =>
        Instant(Property(row, iso)) ?? (Number(Property(row, milliseconds), 0, 253370764799999) is double ms &&
            ms == Math.Truncate(ms) ? DateTimeOffset.FromUnixTimeMilliseconds((long)ms) : null);

    static TimelineCoordinate? Coordinates(JsonElement row) =>
        Coordinates(row, "latitudeE7", "longitudeE7") ?? Coordinates(row, "latE7", "lngE7");

    static TimelineCoordinate? Coordinates(JsonElement row, string latitudeField, string longitudeField)
    {
        if (Number(Property(row, latitudeField), -900_000_000, 900_000_000) is not double latitude ||
            Number(Property(row, longitudeField), -1_800_000_000, 1_800_000_000) is not double longitude ||
            latitude != Math.Truncate(latitude) || longitude != Math.Truncate(longitude))
            return null;
        return new(latitude == 0 ? 0 : latitude / 1e7, longitude == 1_800_000_000 ? -180 : longitude == 0 ? 0 : longitude / 1e7);
    }
}
