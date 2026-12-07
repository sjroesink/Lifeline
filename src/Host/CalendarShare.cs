using System.Text.Json;

namespace Life;

static class CalendarShare
{
    internal const string ToolName = "summarize_calendar";
    internal const string Method = "calendar-series-day-median-v1";
    internal const int MinimumDays = 5;

    sealed record Preview(string Tool, string Selection, Report Result);
    sealed record Report(string Method, string Source, string Dataset, string Metric, string Unit,
        DateOnly From, DateOnly To, string GroupBy, int MinimumDays, Bucket[] Buckets);
    sealed record Bucket(DateOnly From, DateOnly To, int Possible, int Reported, int Excluded, double? Median);

    internal static bool IsValid(JsonElement input)
    {
        if (ReportSharePolicy.Read<Preview>(input) is not { Tool: ToolName, Selection: "series-calendar", Result: { } report }
            || report.Method != Method || report.MinimumDays != MinimumDays || report.Unit == null
            || string.IsNullOrWhiteSpace(report.Source) || string.IsNullOrWhiteSpace(report.Dataset)
            || string.IsNullOrWhiteSpace(report.Metric) || !SeriesCalendar.ValidRange(report.From, report.To)
            || report.GroupBy is not ("week" or "month" or "year") || report.Buckets == null)
            return false;

        var index = 0;
        var from = report.From;
        while (from <= report.To)
        {
            var boundary = NextBoundary(from, report.GroupBy);
            var to = boundary > report.To ? report.To : boundary.AddDays(-1);
            if (index >= report.Buckets.Length || !ValidBucket(report.Buckets[index], from, to))
                return false;
            index++;
            from = boundary;
        }
        return index == report.Buckets.Length;
    }

    static DateOnly NextBoundary(DateOnly day, string groupBy) => groupBy switch
    {
        "week" => day.AddDays(7 - ((int)day.DayOfWeek + 6) % 7),
        "month" => new DateOnly(day.Year, day.Month, 1).AddMonths(1),
        "year" => new DateOnly(day.Year + 1, 1, 1),
        _ => throw new ArgumentOutOfRangeException(nameof(groupBy)),
    };

    static bool ValidBucket(Bucket? bucket, DateOnly from, DateOnly to) =>
        bucket != null && bucket.From == from && bucket.To == to && bucket.Possible == 1 + to.DayNumber - from.DayNumber
        && bucket.Excluded >= 0 && bucket.Excluded <= bucket.Possible
        && bucket.Reported >= 0 && bucket.Reported <= bucket.Possible - bucket.Excluded
        && (bucket.Reported < MinimumDays ? bucket.Median == null : bucket.Median is double value && double.IsFinite(value));
}
