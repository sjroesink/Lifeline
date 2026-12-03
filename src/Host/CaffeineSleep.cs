using System.Globalization;
using Dapper;
using Npgsql;

namespace Life;

record CaffeineGroup(string Exposure, int Count, double Median);
record CaffeineReport(
    CaffeineGroup[] Groups, double? DifferenceMinutes, string Method, string Zone,
    string Outcome, string Unit, string Cutoff, double? Difference, int DaysWithoutOutcome
);

static class CaffeineSleep
{
    internal static async Task<CaffeineReport> Read(DateOnly end, int days, string? outcome, string? cutoff,
        NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct)
    {
        outcome ??= "duration";
        cutoff ??= "14:00";
        if (days is < 1 or > 366 || end.DayNumber < days - 1)
            throw new ArgumentException("Select between 1 and 366 calendar days.");
        if (outcome is not ("duration" or "score"))
            throw new ArgumentException("Choose sleep duration or sleep score.");
        if (!TimeOnly.TryParseExact(cutoff, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new ArgumentException("Choose a local cutoff in HH:mm format.");

        var args = Analysis.Parameters(new { from = end.AddDays(1 - days), to = end, zone = zone.Id, outcome }, cutoffClock: cutoff);
        var query = $"""
            WITH daily AS ({Analysis.Daily}), outcomes AS (
                SELECT exposure,CASE WHEN @outcome='duration' THEN seconds
                    WHEN score BETWEEN 0 AND 100 THEN score END AS value FROM daily
            )
            SELECT exposure,count(*)::int AS count,percentile_cont(0.5) WITHIN GROUP (ORDER BY value) AS median
            FROM outcomes WHERE value IS NOT NULL GROUP BY exposure ORDER BY exposure
            """;
        await using var connection = await db.OpenConnectionAsync(ct);
        var groups = (await connection.QueryAsync<CaffeineGroup>(new CommandDefinition(query, args, cancellationToken: ct))).ToArray();
        var late = groups.FirstOrDefault(g => g.Exposure == "late");
        var without = groups.FirstOrDefault(g => g.Exposure == "without");
        double? difference = late?.Count >= 5 && without?.Count >= 5 ? late.Median - without.Median : null;
        return new(groups, outcome == "duration" ? difference / 60 : null, "sleep-caffeine-v3", zone.Id,
            outcome, outcome == "duration" ? "s" : "points", cutoff, difference, days - groups.Sum(g => g.Count));
    }
}
