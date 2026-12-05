using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using static Life.GoogleTimelineJson;

namespace Life;

internal readonly record struct TimelineCoordinate(double Latitude, double Longitude);

internal sealed record TimelineVisit(
    DateTimeOffset Start, DateTimeOffset End, TimelineCoordinate? Position,
    string? PlaceId, string? PlaceName, string? SemanticType, double? Probability);

internal sealed record TimelineTrip(
    DateTimeOffset Start, DateTimeOffset End, TimelineCoordinate? Origin, TimelineCoordinate? Destination,
    string? Mode, double? DistanceMeters, double? Probability, TimelineRouteEvidence? RouteEvidence = null);

internal sealed record TimelineRouteVertex(TimelineCoordinate Position, [property: JsonPropertyName("gapBefore")] bool GapBefore);

internal sealed record TimelineRouteEvidence(string? Source, IReadOnlyList<TimelineRouteVertex> Waypoints);

internal sealed record TimelineLocation(
    DateTimeOffset At, TimelineCoordinate Position, double? AccuracyMeters = null,
    string? Provider = null, double? AltitudeMeters = null, double? SpeedMetersPerSecond = null);

internal sealed record TimelinePathPoint(TimelineLocation Location, bool GapBefore);

internal sealed record TimelineSegment(
    TimelineVisit? Visit, TimelineTrip? Trip, IReadOnlyList<TimelinePathPoint> Path, int Skipped);

// Parses individual entries of the Android device export. Keep observed positions, Google inferences,
// and the endpoints of inferred trips distinct so a trip can be shown without fabricating a path.
internal static class GoogleTimelineDeviceExport
{
    internal static TimelineSegment ReadSegment(JsonElement row)
    {
        var start = Instant(Property(row, "startTime"), Property(row, "startTimeTimezoneUtcOffsetMinutes"));
        var end = Instant(Property(row, "endTime"), Property(row, "endTimeTimezoneUtcOffsetMinutes"));
        var visit = Property(row, "visit");
        var activity = Property(row, "activity");
        var path = Property(row, "timelinePath");
        var skipped = 0;
        TimelineVisit? parsedVisit = null;
        TimelineTrip? parsedTrip = null;
        var points = new List<TimelinePathPoint>();

        if (visit.ValueKind != JsonValueKind.Undefined)
        {
            if (start is { } begins && end is { } ends && ends >= begins && visit.ValueKind == JsonValueKind.Object)
            {
                var candidate = Property(visit, "topCandidate");
                parsedVisit = new(begins, ends, Position(Property(Property(candidate, "placeLocation"), "latLng")),
                    String(Property(candidate, "placeId")), String(Property(candidate, "name")),
                    String(Property(candidate, "semanticType")), Number(Property(visit, "probability"), 0, 1));
            }
            else skipped++;
        }

        if (activity.ValueKind != JsonValueKind.Undefined)
        {
            if (start is { } begins && end is { } ends && ends >= begins && activity.ValueKind == JsonValueKind.Object)
            {
                var candidate = Property(activity, "topCandidate");
                parsedTrip = new(begins, ends, Position(Property(Property(activity, "start"), "latLng")),
                    Position(Property(Property(activity, "end"), "latLng")), String(Property(candidate, "type")),
                    Number(Property(activity, "distanceMeters"), 0), Number(Property(candidate, "probability"), 0, 1));
            }
            else skipped++;
        }

        if (path.ValueKind == JsonValueKind.Array)
        {
            var gap = true;
            DateTimeOffset? previous = null;
            foreach (var point in path.EnumerateArray())
            {
                var at = Instant(Property(point, "time")) ?? RelativeTime(start, Property(point, "durationMinutesOffsetFromStartTime"));
                if (at is not { } measured || Position(Property(point, "point")) is not { } position)
                {
                    skipped++;
                    gap = true;
                    continue;
                }

                points.Add(new(new(measured, position), gap || measured <= previous));
                previous = measured;
                gap = false;
            }
        }
        else if (path.ValueKind != JsonValueKind.Undefined) skipped++;

        if (parsedVisit == null && parsedTrip == null && points.Count == 0 && skipped == 0) skipped++;
        return new(parsedVisit, parsedTrip, points, skipped);
    }

    internal static TimelineLocation? ReadPosition(JsonElement row)
    {
        var rawPosition = Property(row, "position");
        if (Instant(Property(rawPosition, "timestamp")) is not { } at ||
            (Position(Property(rawPosition, "LatLng")) ?? Position(Property(rawPosition, "latLng"))) is not { } position)
            return null;
        return new(at, position, Number(Property(rawPosition, "accuracyMeters"), 0),
            String(Property(rawPosition, "source")), Number(Property(rawPosition, "altitudeMeters")),
            Number(Property(rawPosition, "speedMetersPerSecond"), 0));
    }

    static DateTimeOffset? RelativeTime(DateTimeOffset? start, JsonElement offset)
    {
        // Guard the addition before converting source supplemental times into instants.
        var upperBound = new DateTimeOffset(9999, 1, 1, 0, 0, 0, TimeSpan.Zero);
        if (start is not { } origin || Number(offset, 0) is not double minutes ||
            minutes >= (upperBound - origin).TotalMinutes)
            return null;
        var at = origin.AddMinutes(minutes);
        return at < upperBound ? at : null;
    }

    static TimelineCoordinate? Position(JsonElement value)
    {
        var text = String(value);
        if (text == null) return null;
        var coordinates = text.StartsWith("geo:", StringComparison.OrdinalIgnoreCase) ? text.AsSpan(4) : text.AsSpan();
        var comma = coordinates.IndexOf(',');
        if (comma < 0 || !Coordinate(coordinates[..comma], 90, out var latitude) ||
            !Coordinate(coordinates[(comma + 1)..], 180, out var longitude))
            return null;
        return new(latitude == 0 ? 0 : latitude, longitude == 180 ? -180 : longitude == 0 ? 0 : longitude);
    }

    static bool Coordinate(ReadOnlySpan<char> value, int bound, out double result) =>
        double.TryParse(value.Trim().TrimEnd('°'), NumberStyles.Float, CultureInfo.InvariantCulture, out result) &&
        double.IsFinite(result) && Math.Abs(result) <= bound;
}
