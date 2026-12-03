using Dapper;
using Npgsql;

namespace Life;

sealed record RecoveryDay(double? Sleep, double? Hrv, double? Rest, double? Score)
{
    public double? Value(string metric) =>
        metric switch
        {
            "sleep" => Sleep,
            "hrv" => Hrv,
            "rest" => Rest,
            "score" => Score,
            _ => throw new ArgumentException("Unknown correlation metric."),
        };

    internal static readonly Dictionary<string, string> Units = new()
    {
        ["sleep"] = "min",
        ["hrv"] = "ms",
        ["rest"] = "bpm",
        ["score"] = "score",
    };

    internal static async Task<RecoveryDay[]> Load(
        NpgsqlConnection connection,
        DateOnly from,
        DateOnly end,
        NpgsqlTransaction? transaction = null
    )
    {
        return (
            await connection.QueryAsync<RecoveryDay>(
                """
                WITH nights_by_day AS (
                    SELECT day, CASE WHEN count(*)=1 THEN max(seconds)/60.0 END sleep,
                        CASE WHEN count(*)=1 THEN max(score) END score FROM nights
                    WHERE day BETWEEN @from AND @end
                        AND NOT EXISTS(SELECT FROM excluded_days x WHERE x.source_id=nights.source_id AND x.day=nights.day)
                    GROUP BY day
                ), values_by_day AS (
                    SELECT day,metric,CASE WHEN count(*)=1 THEN max(value) END value FROM points
                    WHERE metric IN ('hrv.night','heart.rest') AND day BETWEEN @from AND @end
                        AND NOT EXISTS(SELECT FROM excluded_days x WHERE x.source_id=points.source_id AND x.day=points.day)
                        AND ((metric='hrv.night' AND unit='ms') OR (metric='heart.rest' AND unit='bpm'))
                    GROUP BY day,metric
                )
                SELECT n.sleep::float8 sleep,h.value hrv,r.value rest,n.score FROM
                    (SELECT @from::date+i AS day FROM generate_series(0,@days-1) i) d
                    LEFT JOIN nights_by_day n USING (day)
                    LEFT JOIN values_by_day h ON h.day=d.day AND h.metric='hrv.night'
                    LEFT JOIN values_by_day r ON r.day=d.day AND r.metric='heart.rest'
                    ORDER BY d.day
                """,
                new
                {
                    from,
                    end,
                    days = end.DayNumber - from.DayNumber + 1,
                },
                transaction
            )
        ).ToArray();
    }
}
