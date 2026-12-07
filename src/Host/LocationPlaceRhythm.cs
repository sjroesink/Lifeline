namespace Life;

internal sealed record SavedPlaceClockPattern(int Days, int EstimatedDays, int? MedianMinute = null,
    int? FirstMinute = null, int? LastMinute = null, bool Dispersed = false);
internal sealed record SavedPlaceWeekday(int IsoDay, SavedPlaceClockPattern Departure, SavedPlaceClockPattern Arrival);

internal static class LocationPlaceRhythm
{
    const int MinutesPerDay = 24 * 60;
    internal const int MinimumDays = 3;

    internal static IReadOnlyList<SavedPlaceWeekday> Weekdays(IReadOnlyList<SavedPlaceDay> days, TimeZoneInfo zone)
    {
        var perWeekday = days.Where(day => !day.Erased && !day.Truncated)
            .ToLookup(day => ((int)day.Day.DayOfWeek + 6) % 7 + 1);
        return Enumerable.Range(1, 7).Select(day => new SavedPlaceWeekday(day,
            Pattern(perWeekday[day].Select(value => value.FirstDeparture).OfType<SavedPlaceTransition>(), zone),
            Pattern(perWeekday[day].Select(value => value.LastArrival).OfType<SavedPlaceTransition>(), zone))).ToArray();
    }

    static SavedPlaceClockPattern Pattern(IEnumerable<SavedPlaceTransition> transitions, TimeZoneInfo zone)
    {
        var samples = transitions.Select(value =>
        {
            var at = value.FromMs + (value.ToMs - value.FromMs) / 2;
            var clock = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(at), zone);
            return (Minute: clock.Hour * 60 + clock.Minute, value.Estimated);
        }).OrderBy(value => value.Minute).ToArray();
        var estimated = samples.Count(value => value.Estimated);
        if (samples.Length < MinimumDays) return new(samples.Length, estimated);

        // Unwrap around the largest gap, so times just before and after midnight form one cluster.
        var largestGap = 0;
        var startIndex = 0;
        for (var index = 0; index < samples.Length; index++)
        {
            var next = (index + 1) % samples.Length;
            var gap = samples[next].Minute - samples[index].Minute + (next == 0 ? MinutesPerDay : 0);
            if (gap > largestGap) (largestGap, startIndex) = (gap, next);
        }
        if (largestGap <= MinutesPerDay / 2) return new(samples.Length, estimated, Dispersed: true);

        var start = samples[startIndex].Minute;
        var minutes = samples.Select(value => (double)((value.Minute - start + MinutesPerDay) % MinutesPerDay)).ToArray();
        var median = (int)Math.Round(Statistics.Median(minutes), MidpointRounding.AwayFromZero);
        return new(samples.Length, estimated, (start + median) % MinutesPerDay,
            start, (start + MinutesPerDay - largestGap) % MinutesPerDay);
    }
}
