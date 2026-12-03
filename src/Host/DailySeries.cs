namespace Life;

static class DailySeries
{
    internal const string Query = """
        WITH selected AS (
            SELECT day, CASE WHEN value > '-Infinity'::float8 AND value < 'Infinity'::float8 THEN value END AS value
            FROM points p WHERE source_id=@source AND dataset=@dataset AND metric=@metric AND unit=@unit
                AND day BETWEEN @from AND @to
                AND NOT EXISTS(SELECT FROM excluded_days x WHERE x.source_id=p.source_id AND x.day=p.day)
        ), daily AS (
            SELECT day,count(*) AS records,count(value) AS numeric,min(value) AS minimum,
                percentile_cont(0.5) WITHIN GROUP (ORDER BY value) AS median,max(value) AS maximum
            FROM selected GROUP BY day
        )
        SELECT dates.day,coalesce(d.records,0) AS records,coalesce(d.numeric,0) AS numeric,
            d.minimum,d.median,d.maximum
        FROM (SELECT @from::date+i AS day FROM generate_series(0,@to::date-@from::date) i) dates
        LEFT JOIN daily d USING(day) ORDER BY dates.day
        """;

    internal const string History = """
        SELECT * FROM (
            SELECT d.*,count(median) OVER week AS "rollingDays",
                CASE WHEN median IS NOT NULL THEN (avg(median::numeric) OVER week)::float8 END AS "rollingMean"
            FROM (
        """ + Query + """
            ) d WINDOW week AS (ORDER BY day ROWS BETWEEN 6 PRECEDING AND CURRENT ROW)
        ) history WHERE day>=@displayStart ORDER BY day
        """;
}
