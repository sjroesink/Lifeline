using Dapper;
using Npgsql;

namespace Life;

static class Correlations
{
    const string Method = "spearman-calendar-v2";
    static readonly string[] Metrics = ["sleep", "hrv", "rest", "score"];

    record Daily(double? Sleep, double? Hrv, double? Rest, double? Score)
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
    }

    record Pair(DateOnly XDay, DateOnly YDay, double X, double Y);

    record Cell(string X, string Y, int N, int Missing, double? Rho);

    record Interval(double Lower, double Upper, int BlockDays, int Replicates);

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet(
            "/analyses/correlation-matrix",
            async (DateOnly end, int days, int lag, NpgsqlDataSource db, TimeZoneInfo zone) =>
            {
                var rows = await Load(db, end, days, lag);
                var from = end.AddDays(1 - days);
                var cells = new List<Cell>();
                foreach (var x in Metrics)
                foreach (var y in Metrics)
                {
                    var pairs = Match(rows, from, x, y, lag);
                    cells.Add(Summarize(x, y, pairs, days - lag));
                }
                return Results.Ok(
                    new
                    {
                        from,
                        end,
                        lag,
                        zone = zone.Id,
                        method = Method,
                        metrics = Metrics,
                        cells,
                    }
                );
            }
        );
        api.MapGet(
            "/analyses/correlation",
            async (
                string x,
                string y,
                DateOnly end,
                int days,
                int lag,
                bool? detail,
                NpgsqlDataSource db,
                TimeZoneInfo zone
            ) =>
            {
                if (!Metrics.Contains(x) || !Metrics.Contains(y))
                    throw new ArgumentException("Choose two known metrics.");
                var rows = await Load(db, end, days, lag);
                var from = end.AddDays(1 - days);
                var pairs = Match(rows, from, x, y, lag);
                var cell = Summarize(x, y, pairs, days - lag);
                var interval = cell.Rho.HasValue && cell.Missing == 0 ? Bootstrap(pairs) : null;
                var summary = new
                {
                    x,
                    y,
                    from,
                    end,
                    lag,
                    zone = zone.Id,
                    method = Method,
                    cell.N,
                    cell.Missing,
                    cell.Rho,
                    interval,
                };
                if (detail == true)
                    return Results.Ok(new { summary, points = pairs });
                return Results.Ok(summary);
            }
        );
    }

    static async Task<Daily[]> Load(NpgsqlDataSource db, DateOnly end, int days, int lag)
    {
        if (days is < 7 or > 366 || lag is < 0 or > 7)
            throw new ArgumentException("Select 7 to 366 days and a lag between 0 and 7 days.");
        await using var connection = await db.OpenConnectionAsync();
        return (
            await connection.QueryAsync<Daily>(
                """
                WITH nights_by_day AS (
                    SELECT day, CASE WHEN count(*)=1 THEN max(seconds)/60.0 END sleep,
                        CASE WHEN count(*)=1 THEN max(score) END score FROM nights
                    WHERE day BETWEEN @from AND @end GROUP BY day
                ), values_by_day AS (
                    SELECT day,metric,CASE WHEN count(*)=1 THEN max(value) END value FROM points
                    WHERE metric IN ('hrv.night','heart.rest') AND day BETWEEN @from AND @end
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
                    from = end.AddDays(1 - days),
                    end,
                    days,
                }
            )
        ).ToArray();
    }

    static Pair[] Match(Daily[] rows, DateOnly from, string x, string y, int lag)
    {
        var pairs = new List<Pair>();
        for (var i = 0; i < rows.Length - lag; i++)
        {
            if (rows[i].Value(x) is double left && rows[i + lag].Value(y) is double right)
                pairs.Add(new Pair(from.AddDays(i), from.AddDays(i + lag), left, right));
        }
        return pairs.ToArray();
    }

    static Cell Summarize(string x, string y, Pair[] pairs, int possible) =>
        new(
            x,
            y,
            pairs.Length,
            possible - pairs.Length,
            pairs.Length >= 5 ? Statistics.Spearman(pairs.Select(p => (p.X, p.Y)).ToArray()) : null
        );

    static Interval? Bootstrap(Pair[] pairs)
    {
        const int block = 7,
            repeats = 1000;
        if (pairs.Length < 4 * block)
            return null;
        var random = new Random(137);
        var sample = new (double X, double Y)[pairs.Length];
        var estimates = new List<double>(repeats);
        for (var i = 0; i < repeats; i++)
        {
            for (var offset = 0; offset < sample.Length; offset += block)
            {
                var start = random.Next(pairs.Length - block + 1);
                for (var j = 0; j < Math.Min(block, sample.Length - offset); j++)
                {
                    var pair = pairs[start + j];
                    sample[offset + j] = (pair.X, pair.Y);
                }
            }
            if (Statistics.Spearman(sample) is double rho)
                estimates.Add(rho);
        }
        if (estimates.Count < 950)
            return null;
        estimates.Sort();
        return new Interval(
            estimates[(int)Math.Ceiling(estimates.Count * .025) - 1],
            estimates[(int)Math.Ceiling(estimates.Count * .975) - 1],
            block,
            estimates.Count
        );
    }
}
