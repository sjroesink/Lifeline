using Dapper;
using Npgsql;

namespace Life;

static class TrainingRecovery
{
    sealed class NightRow
    {
        public string Day { get; init; } = "";
        public string Exposure { get; init; } = "";
        public int Sessions { get; init; }
        public bool Covered { get; init; }
        public double? Minutes { get; init; }
        public double? Load { get; init; }
        public double? HoursBeforeSleep { get; init; }
        public double? Outcome { get; init; }
    }

    internal static async Task<IResult> Report(
        NpgsqlDataSource db,
        TimeZoneInfo zone,
        DateOnly from,
        DateOnly end,
        string metric,
        CancellationToken ct
    )
    {
        var unit = metric switch
        {
            "sleep" => "min",
            "score" or "energy" => "score",
            "hrv" => "ms",
            "rest" => "bpm",
            _ => throw new ArgumentException(
                "Choose sleep duration, sleep score, nightly HRV, resting heart rate or energy."
            ),
        };
        await using var connection = await db.OpenConnectionAsync(ct);
        var rows = (
            await connection.QueryAsync<NightRow>(
                new CommandDefinition(
                    """
                    WITH candidates AS (
                        SELECT n.*,count(*) OVER (PARTITION BY day) candidates FROM effective_nights n
                        WHERE day BETWEEN @from::date-1 AND @end
                    ), valid AS (
                        SELECT * FROM candidates WHERE candidates=1 AND start_at<end_at AND end_at<=now()
                            AND (end_at AT TIME ZONE @zone)::date=day
                    ), bounds AS (
                        SELECT n.*,p.end_at AS wake FROM valid n JOIN valid p
                            ON p.day=n.day-1 AND p.source_id=n.source_id AND p.end_at<n.start_at
                        WHERE n.day>=@from
                    ), sessions AS MATERIALIZED (
                        SELECT a.*,count(*) OVER (PARTITION BY a.observed_at) same_start,
                            (SELECT CASE WHEN count(DISTINCT value)=1 THEN max(value) END FROM points p
                             WHERE p.source_id=a.source_id AND p.observed_at=a.observed_at AND p.dataset='activities'
                               AND p.metric='activity.activityTrainingLoad' AND unit='score' AND value>=0) training_load
                        FROM garmin_activities a WHERE a.observed_at>=(SELECT min(wake) FROM bounds)
                            AND a.observed_at<(SELECT max(start_at) FROM bounds)
                    ), aligned AS (
                        SELECT n.*, a.sessions,a.conflict,a.minutes,a.load,a.last_start,
                            NOT EXISTS(
                                SELECT FROM generate_series((wake AT TIME ZONE @zone)::date::timestamp,
                                    ((start_at-interval '1 microsecond') AT TIME ZONE @zone)::date::timestamp, interval '1 day') d
                                WHERE NOT EXISTS(SELECT FROM source_windows w JOIN sources s ON s.id=w.source_id
                                    WHERE w.day=d::date AND w.dataset=@verified AND s.kind='garmin-extra' AND s.entity='activities'
                                    AND w.received_at>=least(n.start_at, (d+interval '1 day') AT TIME ZONE @zone))
                            ) covered
                        FROM bounds n CROSS JOIN LATERAL (
                            SELECT count(*)::int sessions, bool_or(overlap='review' OR same_start>1 OR prior_end>extract(epoch FROM observed_at)
                                OR duration>extract(epoch FROM n.start_at-observed_at)) conflict,
                                CASE WHEN count(*)=count(*) FILTER(WHERE duration>0) THEN sum(duration)/60 END minutes,
                                CASE WHEN count(*)=count(training_load) THEN sum(training_load) END load,
                                max(observed_at) last_start
                            FROM (SELECT s.*,max(extract(epoch FROM observed_at)+duration) OVER (
                                ORDER BY observed_at ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING) prior_end
                                FROM sessions s WHERE observed_at>=n.wake AND observed_at<n.start_at) in_window
                        ) a
                    )
                    SELECT to_char(d,'YYYY-MM-DD') AS day,
                        CASE WHEN a.day IS NULL THEN 'unaligned' WHEN conflict THEN 'conflict'
                            WHEN sessions>0 THEN 'trained' WHEN covered THEN 'without' ELSE 'unknown' END exposure,
                        coalesce(sessions,0) sessions,coalesce(covered,false) covered,minutes,load,
                        extract(epoch FROM start_at-last_start)::float8/3600 AS HoursBeforeSleep,
                        CASE @metric WHEN 'sleep' THEN CASE WHEN seconds>0 THEN seconds/60.0 END
                            WHEN 'score' THEN CASE WHEN score BETWEEN 0 AND 100 THEN score END
                            WHEN 'energy' THEN (SELECT percentile_cont(.5) WITHIN GROUP (ORDER BY (values_json->>'score')::float8)
                                FROM entries WHERE NOT deleted AND type='energy' AND observed_at>=a.end_at
                                    AND observed_at<((a.day+1)::timestamp AT TIME ZONE @zone)
                                    AND now()>=((a.day+1)::timestamp AT TIME ZONE @zone))
                    ELSE (SELECT CASE WHEN count(*)=1 AND max(value)>0 THEN max(value) END FROM points
                        WHERE source_id=a.source_id AND day=a.day
                                    AND (metric,unit)=(CASE @metric WHEN 'hrv' THEN 'hrv.night' ELSE 'heart.rest' END, @unit))
                        END::float8 outcome
                    FROM generate_series(@from::date::timestamp,@end::date::timestamp,interval '1 day') d
                        LEFT JOIN aligned a ON a.day=d::date ORDER BY d
                    """,
                    new
                    {
                        from,
                        end,
                        zone = zone.Id,
                        metric,
                        unit,
                        verified = GarminExtra.VerifiedActivityWindow,
                    },
                    cancellationToken: ct
                )
            )
        ).ToArray();
        var trained = Measurements("trained");
        var without = Measurements("without");
        double[] Measurements(string exposure) =>
            rows.Where(r => r.Exposure == exposure)
                .Select(r => r.Outcome)
                .OfType<double>()
                .ToArray();
        double? Median(double[] values) => values.Length == 0 ? null : Statistics.Median(values);
        var trainedMedian = Median(trained);
        var withoutMedian = Median(without);
        return Results.Ok(
            new
            {
                method = "training-waking-window-v1",
                from,
                end,
                zone = zone.Id,
                metric,
                unit,
                trained = trained.Length,
                without = without.Length,
                trainedMedian,
                withoutMedian,
                difference = trained.Length >= 5 && without.Length >= 5
                    ? trainedMedian - withoutMedian
                    : null,
                missingNight = rows.Count(r => r.Exposure == "unaligned"),
                unknownExposure = rows.Count(r => r.Exposure == "unknown"),
                conflicting = rows.Count(r => r.Exposure == "conflict"),
                missingOutcome = rows.Count(r =>
                    (r.Exposure is "trained" or "without") && r.Outcome == null
                ),
                nights = rows.Where(r => r.Exposure is "trained" or "without"),
            }
        );
    }
}
