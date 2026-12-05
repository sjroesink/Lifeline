using System.Globalization;
using System.Text.Json;

namespace Life;

internal readonly record struct TimelineCoordinate(double Latitude, double Longitude);

internal sealed record TimelineVisit(
    DateTimeOffset Start, DateTimeOffset End, TimelineCoordinate? Position,
    string? PlaceId, string? PlaceName, string? SemanticType, double? Probability);

internal sealed record TimelineTrip(
    DateTimeOffset Start, DateTimeOffset End, TimelineCoordinate? Origin, TimelineCoordinate? Destination,
    string? Mode, double? DistanceMeters, double? Probability);

internal sealed record TimelineLocation(
    DateTimeOffset At, TimelineCoordinate Position, double? AccuracyMeters = null,
    string? Provider = null, double? AltitudeMeters = null, double? SpeedMetersPerSecond = null);

internal sealed record TimelinePathPoint(TimelineLocation Location, bool GapBefore);

internal sealed record TimelineDeviceSegment(
    TimelineVisit? Visit, TimelineTrip? Trip, IReadOnlyList<TimelinePathPoint> Path, int Skipped);

// Parses individual entries of the Android device export. Keep observed positions, Google inferences,
// and the endpoints of inferred trips distinct so a trip can be shown without fabricating a path.
internal static class GoogleTimelineDeviceExport
{
    internal static TimelineDeviceSegment ReadSegment(JsonElement row)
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

    static DateTimeOffset? Instant(JsonElement value, JsonElement reportedOffset = default)
    {
        // A wall-clock value without an offset cannot safely be assigned to the host time zone.
        var text = String(value);
        if (text == null || (!text.EndsWith('Z') &&
            (text.Length < 6 || text[^6] is not ('+' or '-') || text[^3] != ':')) ||
            !DateTimeOffset.TryParseExact(text, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var instant) || instant.UtcDateTime.Year is < 1970 or > 9998)
            return null;
        return Number(reportedOffset, -840, 840) is double minutes && minutes == Math.Truncate(minutes)
            ? instant.ToOffset(TimeSpan.FromMinutes(minutes))
            : instant;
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

    static JsonElement Property(JsonElement row, string key) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var value) ? value : default;

    static string? String(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    static double? Number(JsonElement value, double minimum = double.MinValue, double maximum = double.MaxValue)
    {
        var parsed = value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetDouble(out var number) => number,
            JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var number) => number,
            _ => double.NaN
        };
        return double.IsFinite(parsed) && parsed >= minimum && parsed <= maximum ? parsed : null;
    }
}
