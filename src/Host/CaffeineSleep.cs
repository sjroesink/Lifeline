using System.Globalization;
using Dapper;
using Npgsql;

namespace Life;

record CaffeineGroup(string Exposure, int Count, double Median);
record CaffeineNight(DateOnly Day, string Exposure, string Reason, double? Value);
record CaffeineReport(
    CaffeineGroup[] Groups, double? DifferenceMinutes, string Method, string Zone,
    string Outcome, string Unit, string Cutoff, double? Difference, int DaysWithoutOutcome
);

static class CaffeineSleep
{
    internal const string Method = "sleep-caffeine-v3";
    const string Outcomes = $"""
        WITH daily AS ({Analysis.Daily})
        SELECT day,exposure,"exposureReason" AS reason,
            CASE WHEN @outcome='duration' THEN seconds WHEN score BETWEEN 0 AND 100 THEN score END AS value
        FROM daily
        """;

    static DynamicParameters Parameters(DateOnly end, int days, string outcome, string cutoff, TimeZoneInfo zone)
    {
        if (days is < 1 or > 366 || end.DayNumber < days - 1)
            throw new ArgumentException("Select between 1 and 366 calendar days.");
        if (outcome is not ("duration" or "score"))
            throw new ArgumentException("Choose sleep duration or sleep score.");
        if (!TimeOnly.TryParseExact(cutoff, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new ArgumentException("Choose a local cutoff in HH:mm format.");

        return Analysis.Parameters(new { from = end.AddDays(1 - days), to = end, zone = zone.Id, outcome }, cutoffClock: cutoff);
    }

    internal static async Task<CaffeineNight[]> Nights(DateOnly end, int days, string? outcome, string? cutoff,
        NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct)
    {
        var args = Parameters(end, days, outcome ?? "duration", cutoff ?? "14:00", zone);
        await using var connection = await db.OpenConnectionAsync(ct);
        return (await connection.QueryAsync<CaffeineNight>(new CommandDefinition(Outcomes + " ORDER BY day DESC", args, cancellationToken: ct))).ToArray();
    }

    internal static async Task<CaffeineReport> Read(DateOnly end, int days, string? outcome, string? cutoff,
        NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct)
    {
        outcome ??= "duration";
        cutoff ??= "14:00";
        var args = Parameters(end, days, outcome, cutoff, zone);
        var query = $"""
            SELECT exposure,count(*)::int AS count,percentile_cont(0.5) WITHIN GROUP (ORDER BY value) AS median
            FROM ({Outcomes}) outcomes WHERE value IS NOT NULL GROUP BY exposure ORDER BY exposure
            """;
        await using var connection = await db.OpenConnectionAsync(ct);
        var groups = (await connection.QueryAsync<CaffeineGroup>(new CommandDefinition(query, args, cancellationToken: ct))).ToArray();
        var late = groups.FirstOrDefault(g => g.Exposure == "late");
        var without = groups.FirstOrDefault(g => g.Exposure == "without");
        double? difference = late?.Count >= PeriodReports.MinimumDays && without?.Count >= PeriodReports.MinimumDays
            ? PeriodReports.MedianChange(late.Median, without.Median) : null;
        return new(groups, outcome == "duration" ? difference / 60 : null, Method, zone.Id,
            outcome, outcome == "duration" ? "s" : "points", cutoff, difference, days - groups.Sum(g => g.Count));
    }
}
