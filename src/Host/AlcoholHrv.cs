using Dapper;
using Npgsql;

namespace Life;

sealed record AlcoholHrvNight(DateOnly Day, string Exposure, double? Hrv, double? Glasses, bool RecordedIllness);
sealed record AlcoholHrvGroups(int Exposed, int Unexposed, double? ExposedMedian, double? UnexposedMedian,
    double? DifferenceMs);
sealed record AlcoholHrvReport(string Method, DateOnly From, DateOnly End, string Zone, int Exposed, int Unexposed,
    double? ExposedMedian, double? UnexposedMedian, double? MedianLoggedGlasses, double? DifferenceMs,
    int MissingNight, int MissingHrv, int UnknownExposure, AlcoholHrvGroups WithoutRecordedIllness, AlcoholHrvNight[] Nights);

static class AlcoholHrv
{
    internal static async Task<AlcoholHrvReport> Read(DateOnly end, int days, NpgsqlDataSource db, TimeZoneInfo zone,
        CancellationToken ct)
    {
        var from = JournalAnalyses.RangeStart(end, days);
        await using var connection = await db.OpenConnectionAsync(ct);
        var nights = (await connection.QueryAsync<AlcoholHrvNight>(new CommandDefinition($"""
            WITH calendar AS (SELECT CAST(@from AS date)+i AS day FROM generate_series(0,@days-1) i),
            candidates AS (
                SELECT n.*,count(*) OVER(PARTITION BY day) AS candidates
                FROM nights n WHERE day BETWEEN @from AND @end
            ), illness AS MATERIALIZED (
                SELECT (observed_at AT TIME ZONE @zone)::date AS onset,{JournalPeriods.LastReportDay} AS last_day
                FROM entries WHERE NOT deleted AND type='journal.illness' AND observed_at<=now()
            )
            SELECT d.day,CASE WHEN n.start_at IS NULL THEN 'unaligned'
                    WHEN drinks.glasses>0 THEN 'with'
                    WHEN NOT EXISTS (
                        SELECT FROM generate_series((lo AT TIME ZONE @zone)::date::timestamp,
                            ((n.start_at-interval '1 microsecond') AT TIME ZONE @zone)::date::timestamp,interval '1 day') checkday
                        WHERE NOT EXISTS (SELECT FROM entries e WHERE NOT deleted AND type='complete'
                            AND values_json->>'day'=to_char(checkday,'YYYY-MM-DD'))
                    ) THEN 'without' ELSE 'unknown' END AS exposure,
                (SELECT CASE WHEN count(*)=1 THEN max(value) END FROM points p
                    WHERE p.source_id=n.source_id AND p.day=n.day AND p.metric='hrv.night'
                        AND p.unit='ms' AND p.value>0 AND p.value<'Infinity'::float8) AS hrv,drinks.glasses,
                EXISTS (SELECT FROM illness WHERE last_day>=(lo AT TIME ZONE @zone)::date
                    AND onset<=((n.end_at-interval '1 microsecond') AT TIME ZONE @zone)::date) AS RecordedIllness
            FROM calendar d
            LEFT JOIN candidates n ON n.day=d.day AND n.candidates=1 AND n.end_at>n.start_at
            LEFT JOIN nights previous ON previous.source_id=n.source_id AND previous.day=n.day-1
            CROSS JOIN LATERAL (SELECT greatest(n.start_at-interval '24 hours',
                CASE WHEN previous.start_at<previous.end_at AND previous.end_at<n.start_at THEN previous.end_at END) AS lo) bounds
            CROSS JOIN LATERAL (
                SELECT sum((values_json->>'glasses')::float8) AS glasses FROM entries
                WHERE NOT deleted AND type='alcohol' AND observed_at>=lo AND observed_at<n.start_at
                    AND jsonb_typeof(values_json->'glasses')='number' AND (values_json->>'glasses')::numeric>0
                    AND values_json->'abv' IS DISTINCT FROM '0'::jsonb
            ) drinks
            ORDER BY d.day DESC
            """, new { from, end, days, zone = zone.Id }, cancellationToken: ct))).ToArray();
        var exposed = nights.Where(n => n.Exposure == "with" && n.Hrv.HasValue).ToArray();
        var unexposed = nights.Where(n => n.Exposure == "without" && n.Hrv.HasValue).ToArray();
        var all = Compare(exposed, unexposed);
        var withoutIllness = Compare(exposed.Where(n => !n.RecordedIllness).ToArray(),
            unexposed.Where(n => !n.RecordedIllness).ToArray());
        return new("alcohol-waking-window-hrv-v1", from, end, zone.Id,
            all.Exposed, all.Unexposed, all.ExposedMedian, all.UnexposedMedian,
            Median(exposed.Select(n => n.Glasses)), all.DifferenceMs,
            nights.Count(n => n.Exposure == "unaligned"),
            nights.Count(n => n.Exposure != "unaligned" && n.Hrv == null),
            nights.Count(n => n.Exposure == "unknown" && n.Hrv.HasValue), withoutIllness, nights);
    }

    static AlcoholHrvGroups Compare(AlcoholHrvNight[] exposed, AlcoholHrvNight[] unexposed)
    {
        var exposedMedian = Median(exposed.Select(n => n.Hrv));
        var unexposedMedian = Median(unexposed.Select(n => n.Hrv));
        return new(exposed.Length, unexposed.Length, exposedMedian, unexposedMedian,
            exposed.Length >= 5 && unexposed.Length >= 5 ? exposedMedian - unexposedMedian : null);
    }

    static double? Median(IEnumerable<double?> values) =>
        values.OfType<double>().ToArray() is { Length: > 0 } numbers ? Statistics.Median(numbers) : null;
}
