using System.Text.Json.Serialization;
using Npgsql;

namespace Life;

static class RecoveryCalendar
{
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    internal sealed record CalendarCoverage(int Elapsed, int Available, int Overlapping, int Missing, double? Median);
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    internal sealed record RecoveryMonth(int Month, CalendarCoverage Coverage);
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    internal sealed record RecoveryYear(int Year, DateOnly Through, string Zone, string Metric, string Unit,
        Guid? Source, RecoveryBaseline.SourceOption[] Sources, int MinimumDays, CalendarCoverage Total, RecoveryMonth[] Months);

    internal static async Task<RecoveryYear> Read(int year, string metric, Guid? source, TimeZoneInfo zone,
        NpgsqlDataSource db, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone));
        if (year < 1990 || year > today.Year)
            throw new ArgumentException("Select a calendar year from 1990 through the current year.");
        var start = new DateOnly(year, 1, 1);
        var through = year == today.Year ? today : new DateOnly(year, 12, 31);
        var readings = await RecoveryBaseline.Load(metric, start, through, db, ct);
        var months = new List<RecoveryMonth>(12);
        var annualValues = new List<double>();
        int annualOverlap = 0;
        for (int month = 1; month <= 12; month++)
        {
            var first = new DateOnly(year, month, 1);
            int elapsed = Math.Clamp(through.DayNumber - first.DayNumber + 1, 0, DateTime.DaysInMonth(year, month));
            int overlap = 0;
            var values = new List<double>();
            for (int offset = 0; offset < elapsed; offset++)
            {
                var day = first.AddDays(offset);
                if (source == null && readings.HasMultipleSources(day)) overlap++;
                else if (readings.On(day, source)?.Value is double value)
                    values.Add(metric == "sleep" ? value / 60 : value);
            }
            months.Add(new(month, Summarize(elapsed, overlap, values)));
            annualValues.AddRange(values);
            annualOverlap += overlap;
        }
        return new(year, through, zone.Id, metric, RecoveryDay.Units[metric], source, readings.Sources, PeriodReports.MinimumDays,
            Summarize(through.DayNumber - start.DayNumber + 1, annualOverlap, annualValues), months.ToArray());
    }

    static CalendarCoverage Summarize(int elapsed, int overlapping, List<double> values) =>
        new(elapsed, values.Count, overlapping, elapsed - values.Count - overlapping,
            values.Count >= PeriodReports.MinimumDays ? Statistics.Median(values.ToArray()) : null);
}
