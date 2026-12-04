using System.Globalization;

namespace Life;

sealed record SymptomEpisode(DateTime At, string? Until, string Zone)
{
    internal static string Query(bool namedSymptom) => $"""
            SELECT observed_at AS at, values_json->>'end' AS until, zone FROM entries
            WHERE NOT deleted AND {(namedSymptom ? "type='symptom' AND lower(btrim(values_json->>'name'))=lower(@symptom)" : "type='headache'")}
                AND observed_at<@until
                AND (observed_at>=@start OR values_json->>'end' IS NOT NULL)
            ORDER BY observed_at;
            """;

    internal static HashSet<DateOnly> SymptomaticDays(IEnumerable<SymptomEpisode> episodes,
        DateOnly from, DateOnly end, TimeZoneInfo zone)
    {
        DateOnly Day(DateTime utc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, zone));
        var symptomatic = new HashSet<DateOnly>();
        foreach (var episode in episodes)
        {
            var first = Day(episode.At);
            var last = first;
            if (EndUtc(episode) is DateTime finish && finish > episode.At)
                last = Day(finish.AddTicks(-1));
            for (
                var d = first < from ? from : first;
                d <= end && d <= last;
                d = d.AddDays(1)
            )
                symptomatic.Add(d);
        }
        return symptomatic;
    }

    static DateTime? EndUtc(SymptomEpisode h)
    {
        if (
            !DateTime.TryParse(
                h.Until,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var end
            )
        )
            return null;
        if (end.Kind != DateTimeKind.Unspecified)
            return end.ToUniversalTime();
        var zone = TimeZoneInfo.FindSystemTimeZoneById(h.Zone);
        // A missing or repeated clock time still establishes symptoms on that local date.
        if (zone.IsInvalidTime(end))
            end = end.AddHours(1);
        return TimeZoneInfo.ConvertTimeToUtc(end, zone);
    }
}
