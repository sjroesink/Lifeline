using Dapper;
using Npgsql;

namespace Life;

static class AnomalyReports
{
    const int Lookback = 28, MinimumReference = 14;
    const double Threshold = 3.5;

    record Reading(Guid? Source, string? Label, double? Value);
    record AnomalyReference(DateOnly Day, double Value);
    record FlaggedDay(DateOnly Day, Guid Source, string Label, double Value, double Median, double Mad,
        bool High, AnomalyReference[] References);
    record AnomalySummary(string Method, string Metric, string Zone, DateOnly From, DateOnly End, int Days,
        int Lookback, int MinimumReference, double Threshold, int High, int Low, int Typical,
        int Missing, int Insufficient, int ZeroMad);
    record AnomalyReport(AnomalySummary Summary, string Unit, List<FlaggedDay> Flagged);

    internal static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/analyses/anomalies", async (string metric, DateOnly end, int days, NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct) =>
            (await Analyze(metric, end, days, db, zone, false, ct)).Summary).Produces<AnomalySummary>().Produces(400);
        api.MapGet("/analyses/anomalies/days", (string metric, DateOnly end, int days, NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct) =>
            Analyze(metric, end, days, db, zone, true, ct)).Produces<AnomalyReport>().Produces(400);
    }

    static async Task<AnomalyReport> Analyze(string metric, DateOnly end, int days, NpgsqlDataSource db,
        TimeZoneInfo zone, bool detail, CancellationToken ct)
    {
        if (!RecoveryDay.Units.TryGetValue(metric, out var unit) || days is < 1 or > 366 || end.Year < 1990)
            throw new ArgumentException("Select a known metric and one to 366 calendar days.");

        var from = end.AddDays(1 - days);
        var start = from.AddDays(-Lookback);
        await using var connection = await db.OpenConnectionAsync(ct);
        var readings = (await connection.QueryAsync<Reading>(new CommandDefinition("""
            WITH readings AS (
                SELECT day,source_id,CASE @metric WHEN 'sleep' THEN seconds/60.0 ELSE score END AS v
                FROM nights WHERE @metric IN ('sleep','score') AND day BETWEEN @start AND @end
                UNION ALL
                SELECT day,source_id,value FROM points WHERE day BETWEEN @start AND @end
                    AND ((@metric='rest' AND metric='heart.rest' AND unit='bpm') OR
                         (@metric='hrv' AND metric='hrv.night' AND unit='ms'))
            ), unique_days AS (
                SELECT day,(array_agg(source_id))[1] AS source,max(v)::float8 AS value
                FROM readings r WHERE NOT EXISTS(
                    SELECT FROM excluded_days x WHERE x.source_id=r.source_id AND x.day=r.day)
                GROUP BY day HAVING count(*)=1
            )
            SELECT u.source,s.label,CASE WHEN u.value > '-Infinity'::float8 AND u.value < 'Infinity'::float8 THEN u.value END AS value
            FROM (SELECT @start::date + i AS day FROM generate_series(0,@end::date-@start::date) i) d
            LEFT JOIN unique_days u USING(day) LEFT JOIN sources s ON s.id=u.source ORDER BY d.day
            """, new { metric, start, end }, cancellationToken: ct))).ToArray();

        int low = 0, high = 0, typical = 0, missing = 0, insufficient = 0, constant = 0;
        var flagged = new List<FlaggedDay>();
        for (int i = Lookback; i < readings.Length; i++)
        {
            var today = readings[i];
            if (today.Source is not Guid source || today.Value is not double value)
            {
                missing++;
                continue;
            }
            var reference = new List<AnomalyReference>(Lookback);
            for (int j = i - Lookback; j < i; j++)
                if (readings[j].Source == source && readings[j].Value is double previous)
                    reference.Add(new(start.AddDays(j), previous));
            if (reference.Count < MinimumReference)
            {
                insufficient++;
                continue;
            }
            var median = Statistics.Median(reference.Select(r => r.Value).ToArray());
            var mad = Statistics.Median(reference.Select(r => Math.Abs(r.Value - median)).ToArray());
            if (mad == 0)
            {
                constant++;
                continue;
            }
            var z = .67448975 * (value - median) / mad;
            if (Math.Abs(z) <= Threshold)
            {
                typical++;
                continue;
            }
            if (z > 0) high++;
            else low++;
            if (detail) flagged.Add(new(start.AddDays(i), source, today.Label!, value, median, mad, z > 0, reference.ToArray()));
        }
        var summary = new AnomalySummary("rolling-source-mad-v1", metric, zone.Id, from, end, days, Lookback,
            MinimumReference, Threshold, high, low, typical, missing, insufficient, constant);
        return new(summary, unit, flagged);
    }
}
