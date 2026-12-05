namespace Life;

internal sealed record ActivityCoordinate(double Latitude, double Longitude);

internal sealed record LocationActivityInterval(string Id, string Kind, long StartMs, long EndMs,
    IReadOnlyList<ActivityCoordinate> Path, long? ArrivalAfterMs = null, long? DepartureBeforeMs = null,
    double? DistanceMeters = null);

internal static class LocationActivity
{
    const double StopRadiusMeters = 100;
    const float MaximumAccuracyMeters = 50;
    const long MinimumStayMs = 5 * 60_000;
    const double MinimumTripDisplacementMeters = 150;

    internal static IReadOnlyList<LocationActivityInterval> Infer(IReadOnlyList<PhoneLocationPoint> points, long start, long end)
    {
        var result = new List<LocationActivityInterval>();
        var segment = new List<PhoneLocationPoint>();
        PhoneLocationPoint? previous = null;
        foreach (var point in points)
        {
            var sameTrack = previous is not null && previous.DeviceId == point.DeviceId && previous.SessionId == point.SessionId;
            if (!sameTrack || point.GapBefore || !Usable(point))
            {
                ReadSegment(segment, start, end, result);
                segment.Clear();
            }
            if (sameTrack && point.GapBefore && previous is { Mock: false } && !point.Mock &&
                point.ObservedAt > previous.ObservedAt && Overlaps(previous.ObservedAt, point.ObservedAt, start, end))
                result.Add(new(Key("gap", point), "gap", previous.ObservedAt, point.ObservedAt, []));
            if (Usable(point))
                segment.Add(point);
            previous = point;
        }
        ReadSegment(segment, start, end, result);
        return result.OrderBy(item => item.StartMs).ThenBy(item => item.Id, StringComparer.Ordinal).ToArray();
    }

    static void ReadSegment(List<PhoneLocationPoint> points, long start, long end, List<LocationActivityInterval> result)
    {
        if (points.Count < 2)
            return;

        var tripStart = 0;
        var first = 0;
        for (var next = 1; next <= points.Count; next++)
        {
            var anchor = points[first];
            if (next < points.Count &&
                Distance(anchor, points[next]) + anchor.AccuracyMeters!.Value + points[next].AccuracyMeters!.Value <= StopRadiusMeters)
                continue;

            var last = next - 1;
            if (points[last].ObservedAt - anchor.ObservedAt >= MinimumStayMs)
            {
                AddTrip(tripStart, first);
                if (Overlaps(anchor.ObservedAt, points[last].ObservedAt, start, end))
                {
                    var best = anchor;
                    for (var i = first + 1; i <= last; i++)
                        if (points[i].AccuracyMeters < best.AccuracyMeters)
                            best = points[i];
                    result.Add(new(Key("stop", anchor), "stop", anchor.ObservedAt, points[last].ObservedAt,
                        [Position(best)], first > 0 ? points[first - 1].ObservedAt : null,
                        next < points.Count ? points[next].ObservedAt : null));
                }
                tripStart = last;
            }
            first = next;
        }
        AddTrip(tripStart, points.Count - 1);

        void AddTrip(int from, int to)
        {
            if (from >= to || !Overlaps(points[from].ObservedAt, points[to].ObservedAt, start, end))
                return;
            var distance = 0d;
            var displacement = 0d;
            for (var i = from + 1; i <= to; i++)
            {
                distance += Distance(points[i - 1], points[i]);
                displacement = Math.Max(displacement, Distance(points[from], points[i]));
            }
            if (displacement < MinimumTripDisplacementMeters)
                return;
            result.Add(new(Key("trip", points[from]), "trip", points[from].ObservedAt, points[to].ObservedAt,
                points.Skip(from).Take(to - from + 1).Select(Position).ToArray(), DistanceMeters: distance));
        }
    }

    static bool Overlaps(long first, long last, long start, long end) => first < end && last > start;
    static bool Usable(PhoneLocationPoint point) => !point.Mock && point.AccuracyMeters is >= 0 and <= MaximumAccuracyMeters;
    static string Key(string kind, PhoneLocationPoint point) => $"{kind}-{point.DeviceId:N}-{point.Id:N}";
    static ActivityCoordinate Position(PhoneLocationPoint point) => new(point.Latitude, point.Longitude);

    static double Distance(PhoneLocationPoint left, PhoneLocationPoint right)
    {
        const double radians = Math.PI / 180;
        var latitude = Math.Sin((right.Latitude - left.Latitude) * radians / 2);
        var longitude = Math.Sin((right.Longitude - left.Longitude) * radians / 2);
        var a = latitude * latitude + longitude * longitude *
            Math.Cos(left.Latitude * radians) * Math.Cos(right.Latitude * radians);
        return 12_742_000 * Math.Asin(Math.Sqrt(Math.Clamp(a, 0, 1)));
    }
}
